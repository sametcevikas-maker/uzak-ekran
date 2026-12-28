//go:build !windows

// Package disk tells how much room a disk has.
package disk

import "golang.org/x/sys/unix"

// Free returns how many bytes the disk that dir is on has left.
func Free(dir string) (uint64, error) {
	var s unix.Statfs_t
	if err := unix.Statfs(dir, &s); err != nil {
		return 0, err
	}
	return s.Bavail * uint64(s.Bsize), nil
}
