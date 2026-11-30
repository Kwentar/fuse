//go:build !android

package node

import (
	"github.com/wlynxg/anet"
	"net"
)

func routeInterfaces() ([]net.Addr, error) { return anet.InterfaceAddrs() }
