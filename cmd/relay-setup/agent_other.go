//go:build !windows

package main

import (
	"context"
	"net"
	"os"
)

func agentSocket(ctx context.Context) (net.Conn, error) {
	return (&net.Dialer{}).DialContext(ctx, "unix", os.Getenv("SSH_AUTH_SOCK"))
}
