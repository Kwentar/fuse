package node

import (
	"context"
	"time"

	"github.com/libp2p/go-libp2p/core/peer"
)

// cancelRemote is best-effort and does not delay the durable local cancellation.
// Old peers simply reject the unknown action; a completed remote file is never removed.
func (n *Node) cancelRemote(r FileRecord) {
	if r.SHA == "" || n.ctx.Err() != nil {
		return
	}
	n.wg.Add(1)
	go func() {
		defer n.wg.Done()
		ctx, cancel := context.WithTimeout(n.ctx, 3*time.Second)
		defer cancel()
		session := &fileSession{n: n, p: peerID(r.Peer)}
		defer session.close()
		q := fileRequest{Version: 2, ID: r.ID, Name: r.Name, Size: r.Size, SHA: r.SHA, Action: "cancel"}
		reply, e := session.exchange(ctx, q, nil)
		if e == nil && reply.Status == "stored" && reply.Offset == r.Size {
			// Delivery won the race: report that fact instead of a false cancellation.
			n.fileStateMu.Lock()
			current := n.fileRecords[n.fileRecordPath("out", r.Peer, r.ID)]
			n.fileStateMu.Unlock()
			if current.Status == "cancelled" {
				current.Status = "delivered"
				current.Progress = current.Size
				current.CompletedAt = time.Now().UTC().Format(time.RFC3339Nano)
				_ = n.saveFileRecord(current)
			}
		}
	}()
}

// peerID avoids exposing discovery parsing in the hot local cancel path. Peer
// IDs in FileRecord have already been validated when the record was created.
func peerID(raw string) peer.ID {
	id, _ := peer.Decode(raw)
	return id
}
