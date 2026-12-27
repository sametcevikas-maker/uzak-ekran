//go:build !windows

package meetings

import "golang.org/x/sys/unix"

// freeSpace returns how many bytes the disk that dir is on has left.
func freeSpace(dir string) (uint64, error) {
	var s unix.Statfs_t
	if err := unix.Statfs(dir, &s); err != nil {
		return 0, err
	}
	return s.Bavail * uint64(s.Bsize), nil
}
