// relay-setup serves the client install dialog over anonymous stdin/stdout pipes.
package main

import (
	"archive/tar"
	"bytes"
	"context"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/netip"
	"os"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"time"

	"fuse/deploy"
	"fuse/internal/config"
	"github.com/libp2p/go-libp2p/core/peer"
	"golang.org/x/crypto/ssh"
)

type request struct {
	Host, User, Password, Key string
	KeyPEM                    []byte
	SSHPort, RelayPort        int
}

type dialog struct {
	in  *json.Decoder
	out *json.Encoder
}

func (d dialog) event(kind, value string) error {
	return d.out.Encode(map[string]string{"type": kind, "value": value})
}
func (d dialog) ask(kind, value string) (string, error) {
	if err := d.event(kind, value); err != nil {
		return "", err
	}
	var answer struct{ Value *string }
	if err := d.in.Decode(&answer); err != nil || answer.Value == nil {
		return "", errors.New("Операция отменена.")
	}
	return *answer.Value, nil
}

func main() {
	d := dialog{json.NewDecoder(io.LimitReader(os.Stdin, 2<<20)), json.NewEncoder(os.Stdout)}
	var req request
	if d.in.Decode(&req) != nil {
		d.event("error", "Некорректные параметры установки.")
		os.Exit(1)
	}
	exe, err := os.Executable()
	if err == nil {
		var address string
		binary := filepath.Join(filepath.Dir(exe), "relay", "bootstrap-node-linux-amd64")
		if runtime.GOOS == "android" {
			binary = os.Getenv("FUSE_RELAY_PAYLOAD")
		}
		address, err = install(req, binary, d)
		if err == nil {
			d.event("installed", address)
			return
		}
	}
	d.event("error", err.Error())
	os.Exit(1)
}

func install(r request, binary string, d dialog) (string, error) {
	ip, err := netip.ParseAddr(r.Host)
	if err != nil || ip.Zone() != "" || ip.IsUnspecified() || ip.IsMulticast() || r.User == "" || strings.ContainsAny(r.User, "\r\n\x00") || r.SSHPort < 1 || r.SSHPort > 65535 || r.RelayPort < 1 || r.RelayPort > 65535 {
		return "", errors.New("Проверьте IP, пользователя и порты (1–65535).")
	}
	ip = ip.Unmap()
	file, err := os.Open(binary)
	if err != nil {
		return "", errors.New("В сборке отсутствует Linux-компонент relay.")
	}
	defer file.Close()
	d.event("progress", "Подключаемся по SSH…")
	client, err := connectSSH(r, d)
	if err != nil {
		return "", err
	}
	defer client.Close()
	return deployOn(client, file, ip, r.RelayPort, d)
}

// Limit stdout from administrative commands. Never echo server output or credentials to a log.
type limitedOutput struct{ data bytes.Buffer }

func (b *limitedOutput) Write(p []byte) (int, error) {
	if b.data.Len()+len(p) > 8192 {
		return 0, errors.New("Слишком большой ответ сервера.")
	}
	return b.data.Write(p)
}
func command(c *ssh.Client, cmd string, input io.Reader) (string, error) {
	s, err := c.NewSession()
	if err != nil {
		return "", err
	}
	defer s.Close()
	var out limitedOutput
	s.Stdout = &out
	s.Stderr = io.Discard
	s.Stdin = input
	err = s.Run(cmd)
	return strings.TrimSpace(out.data.String()), err
}

// Keep an SSH channel open for the lifetime of the upload directory. EOF on
// a cancelled or disconnected client also runs the remote cleanup.
func holdStage(c *ssh.Client, stage string) (func(), error) {
	s, err := c.NewSession()
	if err != nil {
		return nil, err
	}
	in, err := s.StdinPipe()
	if err != nil {
		s.Close()
		return nil, err
	}
	out, err := s.StdoutPipe()
	if err != nil {
		s.Close()
		return nil, err
	}
	cleanup := "rm -f -- " + stage + "/bootstrap-node " + stage + "/unit " + stage + "/config.json; rmdir -- " + stage
	cmd := "umask 077; mkdir -- " + stage + " || exit 1; trap '" + cleanup + "' EXIT; trap 'exit 1' HUP INT TERM; printf OK; cat >/dev/null"
	if err = s.Start(cmd); err == nil {
		var ready [2]byte
		_, err = io.ReadFull(out, ready[:])
		if err == nil && string(ready[:]) != "OK" {
			err = errors.New("unexpected staging response")
		}
	}
	if err != nil {
		s.Close()
		return nil, err
	}
	return func() { in.Close(); s.Wait(); s.Close() }, nil
}

func deployOn(c *ssh.Client, file *os.File, ip netip.Addr, port int, d dialog) (string, error) {
	d.event("progress", "Проверяем Linux и systemd…")
	uid, err := command(c, `test "$(uname -s)" = Linux && test "$(uname -m)" = x86_64 && test -d /run/systemd/system && command -v tar >/dev/null && command -v flock >/dev/null && id -u`, nil)
	if err != nil {
		return "", errors.New("Требуется Linux x86_64 с systemd, tar и flock.")
	}
	if _, err = strconv.ParseUint(uid, 10, 32); err != nil {
		return "", errors.New("Не удалось определить пользователя сервера.")
	}
	prefix := ""
	var sudoInput io.Reader
	if uid != "0" {
		prefix = "sudo -n -- "
		if _, err = command(c, "sudo -n true", nil); err != nil {
			password, err := d.ask("sudo", "Пароль sudo для установки системной службы")
			if err != nil {
				return "", err
			}
			if strings.ContainsAny(password, "\n\r") {
				return "", errors.New("Некорректный пароль sudo.")
			}
			prefix = "sudo -S -k -p '' -- "
			sudoInput = strings.NewReader(password + "\n")
		}
	}
	var token [16]byte
	if _, err = rand.Read(token[:]); err != nil {
		return "", err
	}
	stage := "/tmp/fuse-relay-" + hex.EncodeToString(token[:])
	cleanup, err := holdStage(c, stage)
	if err != nil {
		return "", errors.New("Не удалось подготовить временный каталог на сервере.")
	}
	defer cleanup()
	family, listen := "ip4", "0.0.0.0"
	if ip.Is6() {
		family, listen = "ip6", "::"
	}
	base := fmt.Sprintf("/%s/%s/tcp/%d", family, ip, port)
	cfg := config.DefaultServer()
	cfg.DataDir = "/var/lib/p2pm-bootstrap/data"
	cfg.Listen = []string{fmt.Sprintf("/%s/%s/tcp/%d", family, listen, port)}
	cfg.Announce = []string{base}
	d.event("progress", "Передаём relay на сервер…")
	if err = upload(c, stage, file, cfg); err != nil {
		return "", errors.New("Не удалось передать компоненты relay.")
	}
	d.event("progress", "Запускаем службу и получаем Peer ID…")
	script := strings.ReplaceAll(deploy.InstallRelay, "\r\n", "\n")
	cmd := prefix + "sh -c '" + strings.ReplaceAll(script, "'", "'\"'\"'") + "' fuse-install " + stage
	id, err := command(c, cmd, sudoInput)
	if err != nil {
		var status *ssh.ExitError
		if errors.As(err, &status) {
			switch status.ExitStatus() {
			case 41:
				return "", errors.New("На сервере уже есть другая установка Fuse. Существующие файлы сохранены.")
			case 42:
				return "", errors.New("Служба не сообщила Peer ID. Проверьте порт и журнал p2pmessenger-bootstrap.service.")
			case 43:
				return "", errors.New("На сервере уже выполняется установка. Повторите позже.")
			}
		}
		return "", errors.New("Служба не запустилась. Проверьте права sudo и журнал systemd на сервере.")
	}
	p, err := peer.Decode(id)
	if err != nil {
		return "", errors.New("Сервер вернул некорректный Peer ID.")
	}
	return base + "/p2p/" + p.String(), nil
}

func upload(c *ssh.Client, stage string, file *os.File, cfg config.Server) error {
	stat, err := file.Stat()
	if err != nil {
		return err
	}
	b, err := json.Marshal(cfg)
	if err != nil {
		return err
	}
	s, err := c.NewSession()
	if err != nil {
		return err
	}
	defer s.Close()
	in, err := s.StdinPipe()
	if err != nil {
		return err
	}
	if err = s.Start("tar -xm -f - -C " + stage); err != nil {
		return err
	}
	w := tar.NewWriter(in)
	unit := bytes.ReplaceAll(deploy.RelayUnit, []byte("\r\n"), []byte("\n"))
	for _, part := range []struct {
		name string
		size int64
		body io.Reader
	}{
		{"bootstrap-node", stat.Size(), file}, {"unit", int64(len(unit)), bytes.NewReader(unit)}, {"config.json", int64(len(b)), bytes.NewReader(b)},
	} {
		if err = w.WriteHeader(&tar.Header{Name: part.name, Mode: 0600, Size: part.size}); err != nil {
			return err
		}
		if _, err = io.CopyN(w, part.body, part.size); err != nil {
			return err
		}
	}
	if err = w.Close(); err != nil {
		return err
	}
	if err = in.Close(); err != nil {
		return err
	}
	return s.Wait()
}

func connectSSH(r request, d dialog) (*ssh.Client, error) {
	auth, closeAuth, err := authMethods(r, d)
	if err != nil {
		return nil, err
	}
	defer closeAuth()
	cb, err := hostKeys(d)
	if err != nil {
		return nil, err
	}
	target := net.JoinHostPort(r.Host, strconv.Itoa(r.SSHPort))
	ctx, cancel := context.WithTimeout(context.Background(), 12*time.Second)
	defer cancel()
	socket, err := (&net.Dialer{}).DialContext(ctx, "tcp", target)
	if err != nil {
		return nil, errors.New("SSH не отвечает. Проверьте IP и порт.")
	}
	socket.SetDeadline(time.Now().Add(8 * time.Minute))
	var hostErr error
	config := &ssh.ClientConfig{User: r.User, Auth: auth, HostKeyCallback: func(host string, remote net.Addr, k ssh.PublicKey) error {
		hostErr = cb(host, remote, k)
		return hostErr
	}}
	conn, ch, requests, err := ssh.NewClientConn(socket, target, config)
	if err != nil {
		socket.Close()
		if hostErr != nil {
			return nil, hostErr
		}
		return nil, errors.New("SSH-вход не удался. Проверьте пользователя, пароль или ключ.")
	}
	return ssh.NewClient(conn, ch, requests), nil
}
