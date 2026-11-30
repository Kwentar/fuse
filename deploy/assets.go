package deploy

import _ "embed"

//go:embed bootstrap-node.service
var RelayUnit []byte

//go:embed install-relay.sh
var InstallRelay string
