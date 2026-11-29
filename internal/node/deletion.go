package node

import (
	"errors"
	"fmt"
	"os"
)

// DeleteFile hides the transfer locally and optionally removes its local bytes.
// It never deletes a remote peer's copy. Hidden records retain protocol metadata.
func (n *Node) DeleteFile(id string, deleteLocal bool) error {
	rows, e := n.Files("")
	if e != nil {
		return e
	}
	for _, r := range rows {
		if r.ID != id {
			continue
		}
		if r.Direction == "out" && r.Status != "delivered" && r.Status != "cancelled" {
			if e = n.FileAction(id, "cancel"); e != nil {
				return e
			}
			r.Status = "cancelled"
		}
		r.Hidden = true
		if e = n.saveFileRecord(r); e != nil {
			return e
		}
		if !deleteLocal {
			return nil
		}
		paths := []string{r.Path}
		if r.Direction == "in" && r.ExportPath != "" && r.ExportPath != r.Path {
			paths = append(paths, r.ExportPath)
		}
		var failures []error
		for _, path := range paths {
			if path == "" {
				continue
			}
			info, err := os.Lstat(path)
			if os.IsNotExist(err) {
				continue
			}
			if err != nil {
				failures = append(failures, err)
				continue
			}
			if !info.Mode().IsRegular() {
				failures = append(failures, fmt.Errorf("DELETE_FILE_REQUIRES_REGULAR_FILE: %s", r.Name))
				continue
			}
			if err = os.Remove(path); err != nil {
				failures = append(failures, err)
			}
		}
		return errors.Join(failures...)
	}
	return errors.New("FILE_NOT_FOUND")
}
