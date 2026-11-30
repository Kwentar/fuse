package node

import (
	"crypto/sha256"
	"encoding/hex"
	"os"
	"path/filepath"
	"testing"
	"time"

	"github.com/google/uuid"
)

func TestCancelOutgoingFilePersistsAndPreservesSource(t *testing.T) {
	_, a, b, _, _ := directPair(t)
	defer b.Close()
	if e := a.AddContact(b.Host.ID(), "B"); e != nil {
		t.Fatal(e)
	}
	path := filepath.Join(t.TempDir(), "source.bin")
	if e := os.WriteFile(path, make([]byte, 32<<20), 0600); e != nil {
		t.Fatal(e)
	}
	r, e := a.QueueFile(b.Host.ID(), path, uuid.NewString())
	if e != nil {
		t.Fatal(e)
	}
	if e = a.FileAction(r.ID, "cancel"); e != nil {
		t.Fatal(e)
	}
	deadline := time.Now().Add(5 * time.Second)
	for {
		a.jobsMu.Lock()
		_, running := a.fileJobs[r.ID]
		a.jobsMu.Unlock()
		if !running || time.Now().After(deadline) {
			break
		}
		time.Sleep(20 * time.Millisecond)
	}
	rows, e := a.Files("")
	if e != nil || len(rows) != 1 || rows[0].Status != "cancelled" {
		t.Fatal("local cancellation not persisted", rows, e)
	}
	if e = a.loadFiles(); e != nil {
		t.Fatal(e)
	}
	rows, _ = a.Files("")
	if len(rows) != 1 || rows[0].Status != "cancelled" {
		t.Fatal("cancelled task became resumable after reload", rows)
	}
	if st, e := os.Stat(path); e != nil || st.Size() != 32<<20 {
		t.Fatal("source file changed", st, e)
	}
}

func TestDeleteFileHonorsLocalDeletionChoice(t *testing.T) {
	_, a, b, _, _ := directPair(t)
	defer b.Close()
	if e := a.AddContact(b.Host.ID(), "B"); e != nil {
		t.Fatal(e)
	}
	for _, deleteLocal := range []bool{false, true} {
		path := filepath.Join(t.TempDir(), "delete-source.bin")
		if e := os.WriteFile(path, []byte("source"), 0600); e != nil {
			t.Fatal(e)
		}
		r, e := a.QueueFile(b.Host.ID(), path, uuid.NewString())
		if e != nil {
			t.Fatal(e)
		}
		if e = a.DeleteFile(r.ID, deleteLocal); e != nil {
			t.Fatal(e)
		}
		rows, e := a.Files("")
		var current *FileRecord
		for i := range rows {
			if rows[i].ID == r.ID {
				current = &rows[i]
			}
		}
		if e != nil || current == nil || !current.Hidden {
			t.Fatal("file record was not hidden", rows, e)
		}
		_, statErr := os.Stat(path)
		if deleteLocal && !os.IsNotExist(statErr) {
			t.Fatal("local file was not deleted", statErr)
		}
		if !deleteLocal && statErr != nil {
			t.Fatal("source deleted despite deleteLocal=false", statErr)
		}
		if current.Status != "cancelled" {
			t.Fatal("active deletion did not cancel transfer", *current)
		}
	}
}

func TestCancelRemovesOnlyPartialReceiverCopy(t *testing.T) {
	ctx, a, b, _, _ := directPair(t)
	defer b.Close()
	if e := a.AddContact(b.Host.ID(), "B"); e != nil {
		t.Fatal(e)
	}
	if e := b.AddContact(a.Host.ID(), "A"); e != nil {
		t.Fatal(e)
	}
	data := []byte("partial data must be removed")
	h := sha256.Sum256(data)
	q := fileRequest{Version: 2, ID: uuid.NewString(), Name: "partial.bin", Size: int64(len(data)), SHA: hex.EncodeToString(h[:]), Action: "chunk", Length: 5}
	chunkHash := sha256.Sum256(data[:5])
	q.ChunkSHA = hex.EncodeToString(chunkHash[:])
	reply, _, e := a.fileExchange(ctx, b.Host.ID(), q, data[:5])
	if e != nil || reply.Status != "accepted" {
		t.Fatal(reply, e)
	}
	rows, e := b.Files(a.Host.ID().String())
	if e != nil || len(rows) != 1 || rows[0].Progress != 5 {
		t.Fatal(rows, e)
	}
	partialPath := rows[0].Path
	q.Action, q.Offset, q.Length = "cancel", 0, 0
	q.ChunkSHA = ""
	reply, _, e = a.fileExchange(ctx, b.Host.ID(), q, nil)
	if e != nil || reply.Status != "cancelled" {
		t.Fatal(reply, e)
	}
	if _, e = os.Stat(partialPath); !os.IsNotExist(e) {
		t.Fatal("partial receiver copy still exists", e)
	}
	rows, e = b.Files(a.Host.ID().String())
	if e != nil || len(rows) != 1 || rows[0].Status != "cancelled" {
		t.Fatal("receiver cancellation not recorded", rows, e)
	}
}
