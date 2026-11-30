package deploy

import (
	"errors"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
)

// Exercise the actual installer in a temporary tree. Only systemd/journald
// are simulated on Linux. Git's minimal sh on Windows also lacks some utilities.
func TestInstallRetryAndCollision(t *testing.T) {
	sh := os.Getenv("FUSE_TEST_SH")
	if sh == "" {
		var err error
		sh, err = exec.LookPath("sh")
		if err != nil {
			t.Skip("requires a POSIX shell")
		}
	}
	root := t.TempDir()
	for _, dir := range []string{"opt", "units", "lock", "state/private", "stage"} {
		if err := os.MkdirAll(filepath.Join(root, dir), 0700); err != nil {
			t.Fatal(err)
		}
	}
	put := func(name, value string) {
		t.Helper()
		if err := os.WriteFile(filepath.Join(root, name), []byte(value), 0600); err != nil {
			t.Fatal(err)
		}
	}
	put("stage/bootstrap-node", "original")
	put("stage/unit", "unit")
	put("stage/config.json", "config")
	body := strings.ReplaceAll(InstallRelay, "\r\n", "\n")
	body = strings.NewReplacer("/etc/systemd/system", "./units", "/run/fuse-relay-install.lock", "./lock/fuse-relay-install.lock", "/var/lib", "./state", "/opt/", "./opt/").Replace(body)
	preamble := `
systemctl() {
    case "$1" in
        show) if [ "$4" = InvocationID ]; then echo fixture; else echo not-found; fi ;;
        enable) test ! -f ./fail-start ;;
        *) return 0 ;;
    esac
}
journalctl() { echo '{"peer_id":"TestPeer123"}'; }
`
	if runtime.GOOS == "windows" {
		preamble += `
PATH=/usr/bin:$PATH
flock() { :; }
install() { cp -- "$3" "$4"; }
chmod() { :; }
ln() { test ! -e "$2" && cp -- "$1" "$2"; }
seq() { echo 1; }
`
	}
	script := filepath.Join(root, "installer.sh")
	if err := os.WriteFile(script, []byte(preamble+body), 0600); err != nil {
		t.Fatal(err)
	}
	run := func(want int) {
		t.Helper()
		cmd := exec.Command(sh, "installer.sh", "stage")
		cmd.Dir = root
		out, err := cmd.CombinedOutput()
		code := 0
		if err != nil {
			var e *exec.ExitError
			if !errors.As(err, &e) {
				t.Fatal(err)
			}
			code = e.ExitCode()
		}
		if code != want || (want == 0 && strings.TrimSpace(string(out)) != "TestPeer123") {
			t.Fatalf("exit=%d wanted=%d, output %s", code, want, out)
		}
	}
	put("fail-start", "")
	run(1)
	if err := os.Remove(filepath.Join(root, "fail-start")); err != nil {
		t.Fatal(err)
	}
	run(0)
	put("stage/bootstrap-node", "replacement")
	run(0)
	installed := filepath.Join(root, "opt", "p2pmessenger")
	if err := os.Remove(filepath.Join(installed, ".fuse-installer-v1")); err != nil {
		t.Fatal(err)
	}
	run(41)
	data, err := os.ReadFile(filepath.Join(installed, "bootstrap-node"))
	if err != nil || string(data) != "original" {
		t.Fatal("existing executable changed", err)
	}
}
