package main

import (
	"archive/tar"
	"bytes"
	"crypto/ed25519"
	"crypto/rand"
	"encoding/json"
	"encoding/pem"
	"errors"
	"io"
	"net"
	"net/netip"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"

	"fuse/internal/config"
	lpcrypto "github.com/libp2p/go-libp2p/core/crypto"
	"github.com/libp2p/go-libp2p/core/peer"
	"golang.org/x/crypto/ssh"
)

func generatedSigner(t *testing.T) ssh.Signer {
	t.Helper()
	_, key, err := ed25519.GenerateKey(rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	s, err := ssh.NewSignerFromKey(key)
	if err != nil {
		t.Fatal(err)
	}
	return s
}

func TestInstallerPinsHost(t *testing.T) {
	key := generatedSigner(t).PublicKey()
	other := generatedSigner(t).PublicKey()
	file := filepath.Join(t.TempDir(), "ssh", "known_hosts")
	var feedback bytes.Buffer
	d := dialog{json.NewDecoder(strings.NewReader(`{"value":"trust"}`)), json.NewEncoder(&feedback)}
	check := checkHostFile(file, d)
	addr := &net.TCPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 2222}
	if err := check(addr.String(), addr, key); err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(feedback.String(), ssh.FingerprintSHA256(key)) {
		t.Fatal("missing host fingerprint")
	}
	feedback.Reset()
	if err := check(addr.String(), addr, key); err != nil {
		t.Fatal(err)
	}
	if err := check(addr.String(), addr, other); err == nil {
		t.Fatal("changed host key accepted")
	}
	if feedback.Len() != 0 {
		t.Fatal("prompted to override changed host key")
	}
}

func TestEncryptedKeyAndCancellation(t *testing.T) {
	_, key, err := ed25519.GenerateKey(rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	block, err := ssh.MarshalPrivateKeyWithPassphrase(key, "fixture", []byte("fixture phrase"))
	if err != nil {
		t.Fatal(err)
	}
	path := filepath.Join(t.TempDir(), "fixture.key")
	if err = os.WriteFile(path, pem.EncodeToMemory(block), 0600); err != nil {
		t.Fatal(err)
	}
	var inlineEvents bytes.Buffer
	inline := dialog{json.NewDecoder(strings.NewReader(`{"value":"fixture phrase"}`)), json.NewEncoder(&inlineEvents)}
	methods, closeKey, err := authMethods(request{KeyPEM: pem.EncodeToMemory(block)}, inline)
	closeKey()
	if err != nil || len(methods) != 1 || strings.Contains(inlineEvents.String(), "fixture phrase") {
		t.Fatal("inline encrypted key authentication", err)
	}
	for _, answer := range []string{`{"value":"fixture phrase"}`, `{"value":null}`} {
		var output bytes.Buffer
		d := dialog{json.NewDecoder(strings.NewReader(answer)), json.NewEncoder(&output)}
		methods, done, err := authMethods(request{Key: path}, d)
		done()
		if (err == nil) != (answer != `{"value":null}`) {
			t.Fatal("unexpected key prompt result", err)
		}
		if err == nil && len(methods) != 1 {
			t.Fatal("expected public-key authentication")
		}
		if !strings.Contains(output.String(), "key_password") || strings.Contains(output.String(), "fixture phrase") {
			t.Fatal("incorrect credential prompt")
		}
	}
}

// A disposable SSH endpoint runs the real handshake, session channels and tar
// upload. It substitutes the OS commands so no systemd or VPS is modified.
func TestSSHDeployment(t *testing.T) {
	t.Run("root", func(t *testing.T) { testSSHDeployment(t, false) })
	t.Run("sudo", func(t *testing.T) { testSSHDeployment(t, true) })
}
func testSSHDeployment(t *testing.T, useSudo bool) {
	host := generatedSigner(t)
	key, _, err := lpcrypto.GenerateEd25519Key(rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	id, err := peer.IDFromPrivateKey(key)
	if err != nil {
		t.Fatal(err)
	}
	listener, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer listener.Close()
	const credential = "fixture-password"
	cfg := &ssh.ServerConfig{PasswordCallback: func(meta ssh.ConnMetadata, p []byte) (*ssh.Permissions, error) {
		if meta.User() != "fixture" || string(p) != credential {
			return nil, errors.New("fixture auth failed")
		}
		return nil, nil
	}}
	cfg.AddHostKey(host)
	var sessions sync.WaitGroup
	ended := make(chan struct{})
	go func() {
		defer close(ended)
		sock, e := listener.Accept()
		if e != nil {
			return
		}
		defer sock.Close()
		sock.SetDeadline(time.Now().Add(15 * time.Second))
		server, channels, reqs, e := ssh.NewServerConn(sock, cfg)
		if e != nil {
			return
		}
		defer server.Close()
		go ssh.DiscardRequests(reqs)
		for incoming := range channels {
			ch, rq, e := incoming.Accept()
			if e != nil {
				continue
			}
			sessions.Add(1)
			go func() {
				defer sessions.Done()
				defer ch.Close()
				for req := range rq {
					if req.Type != "exec" {
						req.Reply(false, nil)
						continue
					}
					var value struct{ Cmd string }
					ssh.Unmarshal(req.Payload, &value)
					req.Reply(true, nil)
					cmd := value.Cmd
					status := uint32(0)
					switch {
					case strings.HasPrefix(cmd, "test "):
						if useSudo {
							io.WriteString(ch, "1000\n")
						} else {
							io.WriteString(ch, "0\n")
						}
					case cmd == "sudo -n true":
						status = 1
					case strings.HasPrefix(cmd, "umask "):
						io.WriteString(ch, "OK")
						io.Copy(io.Discard, ch)
					case strings.HasPrefix(cmd, "tar "):
						tr := tar.NewReader(ch)
						found := map[string]bool{}
						for {
							h, err := tr.Next()
							if err == io.EOF {
								break
							}
							if err != nil {
								t.Error(err)
								break
							}
							data, err := io.ReadAll(tr)
							if err != nil {
								t.Error(err)
								break
							}
							found[h.Name] = true
							switch h.Name {
							case "config.json":
								var c config.Server
								if err = json.Unmarshal(data, &c); err != nil || c.Validate() != nil || c.Announce[0] != "/ip4/192.0.2.1/tcp/4747" {
									t.Error("wrong server configuration")
								}
							case "unit":
								if bytes.Contains(data, []byte{'\r'}) || !bytes.Contains(data, []byte("DynamicUser=yes")) {
									t.Error("wrong systemd unit")
								}
							case "bootstrap-node":
								if string(data) != "test ELF payload" {
									t.Error("wrong payload")
								}
							default:
								t.Error("unexpected archive entry")
							}
						}
						if len(found) != 3 {
							t.Error("incomplete upload")
						}
						io.Copy(io.Discard, ch)
					case strings.HasPrefix(cmd, "sh -c ") && !useSudo:
						io.WriteString(ch, id.String()+"\n")
					case strings.HasPrefix(cmd, "sudo -S -k -p '' -- sh -c ") && useSudo:
						input, err := io.ReadAll(ch)
						if err != nil || string(input) != "fixture sudo password\n" || strings.Contains(cmd, "fixture sudo password") {
							t.Error("sudo authentication was not isolated from command arguments")
						}
						io.WriteString(ch, id.String()+"\n")
					default:
						t.Error("unexpected remote operation")
						status = 1
					}
					ch.SendRequest("exit-status", false, ssh.Marshal(struct{ Status uint32 }{status}))
					return
				}
			}()
		}
		sessions.Wait()
	}()
	var events bytes.Buffer
	d := dialog{json.NewDecoder(strings.NewReader(`{"value":"fixture sudo password"}`)), json.NewEncoder(&events)}
	auth, done, err := authMethods(request{Password: credential}, d)
	if err != nil {
		t.Fatal(err)
	}
	defer done()
	c, err := ssh.Dial("tcp", listener.Addr().String(), &ssh.ClientConfig{User: "fixture", Auth: auth, HostKeyCallback: ssh.FixedHostKey(host.PublicKey()), Timeout: 5 * time.Second})
	if err != nil {
		t.Fatal(err)
	}
	defer func() { c.Close(); <-ended }()
	path := filepath.Join(t.TempDir(), "bootstrap-node")
	if err = os.WriteFile(path, []byte("test ELF payload"), 0600); err != nil {
		t.Fatal(err)
	}
	file, err := os.Open(path)
	if err != nil {
		t.Fatal(err)
	}
	defer file.Close()
	address, err := deployOn(c, file, netip.MustParseAddr("192.0.2.1"), 4747, d)
	if err != nil || address != "/ip4/192.0.2.1/tcp/4747/p2p/"+id.String() {
		t.Fatal("incorrect relay result", err)
	}
	if strings.Contains(events.String(), credential) || strings.Contains(events.String(), "fixture sudo password") {
		t.Fatal("credential appeared in output")
	}
}
