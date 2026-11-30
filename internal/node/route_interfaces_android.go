package node

import (
	"net"
	"os"
	"strings"

	"github.com/wlynxg/anet"
)

// LinkProperties carries the real Wi-Fi prefix even when the app UID cannot
// enumerate netlink interfaces. Keep the host bits for listener announcements.
func routeInterfaces() ([]net.Addr, error) {
	var addresses []net.Addr
	data, readErr := os.ReadFile(os.Getenv("FUSE_ANDROID_LINKS"))
	if readErr != nil {
		return anet.InterfaceAddrs()
	}
	for _, raw := range strings.Fields(string(data)) {
		ip, subnet, e := net.ParseCIDR(raw)
		if e != nil || !ip.IsPrivate() {
			continue
		}
		ones, _ := subnet.Mask.Size()
		if ones == 0 {
			continue
		}
		subnet.IP = ip
		addresses = append(addresses, subnet)
	}
	if len(addresses) == 0 {
		return anet.InterfaceAddrs()
	}
	return addresses, nil
}
