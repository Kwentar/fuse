package main

import (
	"context"
	"errors"
	"net"
	"os"
	"path/filepath"
	"strings"
	"time"

	"golang.org/x/crypto/ssh"
	"golang.org/x/crypto/ssh/agent"
	"golang.org/x/crypto/ssh/knownhosts"
)

func hostKeys(d dialog) (ssh.HostKeyCallback, error) {
	home, err := os.UserHomeDir()
	if err != nil {
		return nil, err
	}
	return checkHostFile(filepath.Join(home, ".ssh", "known_hosts"), d), nil
}
func checkHostFile(path string, d dialog) ssh.HostKeyCallback {
	return func(host string, remote net.Addr, key ssh.PublicKey) error {
		// Re-read on each connection, including pins recorded by native OpenSSH.
		_, err := os.Stat(path)
		if err == nil {
			check, err := knownhosts.New(path)
			if err != nil {
				return errors.New("Не удалось прочитать SSH known_hosts.")
			}
			err = check(host, remote, key)
			if err == nil {
				return nil
			}
			var unknown *knownhosts.KeyError
			if !errors.As(err, &unknown) || len(unknown.Want) > 0 {
				return errors.New("SSH-ключ сервера расходится с known_hosts. Проверьте сервер у провайдера.")
			}
		} else if !os.IsNotExist(err) {
			return errors.New("Нет доступа к SSH known_hosts.")
		}
		answer, err := d.ask("host_key", ssh.FingerprintSHA256(key))
		if err != nil || answer != "trust" {
			return errors.New("SSH-ключ сервера не подтверждён.")
		}
		if err = os.MkdirAll(filepath.Dir(path), 0700); err != nil {
			return err
		}
		f, err := os.OpenFile(path, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0600)
		if err != nil {
			return errors.New("Не удалось сохранить открытый SSH-ключ сервера.")
		}
		_, err = f.WriteString("\n" + knownhosts.Line([]string{host}, key) + "\n")
		closeErr := f.Close()
		if err != nil {
			return err
		}
		return closeErr
	}
}

func authMethods(r request, d dialog) ([]ssh.AuthMethod, func(), error) {
	closeAuth := func() {}
	var methods []ssh.AuthMethod
	if r.Key != "" || len(r.KeyPEM) > 0 {
		key := r.KeyPEM
		if len(key) > 1<<20 {
			return nil, closeAuth, errors.New("Файл SSH-ключа слишком большой.")
		}
		if r.Key != "" {
			st, err := os.Stat(r.Key)
			if err != nil || !st.Mode().IsRegular() || st.Size() > 1<<20 {
				return nil, closeAuth, errors.New("Выберите файл приватного SSH-ключа.")
			}
			key, err = os.ReadFile(r.Key)
			if err != nil {
				return nil, closeAuth, errors.New("Не удалось открыть выбранный SSH-ключ.")
			}
		}
		defer clear(key)
		signer, err := ssh.ParsePrivateKey(key)
		var encrypted *ssh.PassphraseMissingError
		if errors.As(err, &encrypted) {
			value, err := d.ask("key_password", "Парольная фраза выбранного SSH-ключа")
			if err != nil {
				return nil, closeAuth, err
			}
			signer, err = ssh.ParsePrivateKeyWithPassphrase(key, []byte(value))
			if err != nil {
				return nil, closeAuth, errors.New("Ключ не удалось расшифровать.")
			}
		} else if err != nil {
			return nil, closeAuth, errors.New("Формат SSH-ключа не распознан.")
		}
		methods = append(methods, ssh.PublicKeys(signer))
	} else if r.Password == "" {
		ctx, cancel := context.WithTimeout(context.Background(), time.Second)
		defer cancel()
		if conn, err := agentSocket(ctx); err == nil {
			closeAuth = func() { conn.Close() }
			methods = append(methods, ssh.PublicKeysCallback(agent.NewClient(conn).Signers))
		}
	}
	if r.Password != "" {
		methods = append(methods, ssh.Password(r.Password))
		methods = append(methods, ssh.KeyboardInteractive(func(_, _ string, questions []string, echo []bool) ([]string, error) {
			if len(questions) != 1 || len(echo) != 1 || echo[0] || !strings.Contains(strings.ToLower(questions[0]), "password") {
				return nil, errors.New("Сервер запросил другой способ аутентификации.")
			}
			return []string{r.Password}, nil
		}))
	}
	if len(methods) == 0 {
		return nil, closeAuth, errors.New("Введите пароль, выберите SSH-ключ или подключите SSH-агент.")
	}
	return methods, closeAuth, nil
}
