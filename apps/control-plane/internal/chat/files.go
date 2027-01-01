package chat

import (
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"
	"time"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/disk"
	"uzek.local/control-plane/internal/quota"
)

const (
	maxFileName = 200 // characters
	unsentAge   = 24 * time.Hour
	// uploadStall is how long an upload may stand still.
	uploadStall = time.Minute
)

// File is a file in a message.
type File struct {
	ID   string `json:"id"`
	Name string `json:"name"`
	Size int64  `json:"size"`
	// Type is one of shownTypes, or "" for a file the panel only offers to save.
	Type string `json:"type"`
}

// shownTypes are the files a browser may open in the panel's own address: ones
// that cannot run anything there. The sender only claims a type; with nosniff
// the worst a wrong claim does is a picture that does not open.
var shownTypes = map[string]bool{
	"image/png": true, "image/jpeg": true, "image/gif": true, "image/webp": true,
	"video/mp4": true, "video/webm": true,
	"audio/mpeg": true, "audio/mp4": true, "audio/ogg": true, "audio/webm": true, "audio/wav": true,
}

const partial = ".part"

func (s *Service) path(id string) string { return filepath.Join(s.opts.FilesDir, id) }

// openFiles makes the directory and clears uploads that a stop cut off.
func (s *Service) openFiles() error {
	if err := os.MkdirAll(s.opts.FilesDir, 0o700); err != nil {
		return fmt.Errorf("chat files: %w", err)
	}
	cut, err := filepath.Glob(s.path("*" + partial))
	for _, f := range cut {
		err = errors.Join(err, os.Remove(f))
	}
	return err
}

// fileName is a name that is safe to save a file under, on any computer.
func fileName(name string) (string, bool) {
	name = strings.Map(func(r rune) rune {
		if strings.ContainsRune(`/\:*?"<>|`, r) {
			return '_'
		}
		return r
	}, name)
	name, ok := oneLine(name, maxFileName)
	name = strings.TrimLeft(name, ". ")
	return name, ok && name != ""
}

// keepFree is how much of the disk files leave alone.
const keepFree = 2 << 30

// room says whether size more bytes fit.
func (s *Service) room(size int64) error {
	if size > s.opts.MaxFile {
		return errTooLarge
	}
	used, err := s.store.FilesSize()
	if err != nil {
		return err
	}
	if used+size > s.opts.MaxTotal {
		return errFull
	}
	// The databases are on the same disk: they stop working when it is full.
	if left, err := disk.Free(s.opts.FilesDir); err == nil && left < uint64(size)+keepFree {
		return errFull
	}
	return nil
}

// Stored returns what the files in the conversations of some users take, in
// bytes: also those sent by somebody whose account is gone.
func (s *Service) Stored(users []string) (int64, error) {
	if s == nil {
		return 0, nil
	}
	return s.store.FilesSizeOf(users)
}

// upload saves a file for a message that u is about to send.
func (s *Service) upload(chat string, u *auth.User, name, claimed string, size int64, body io.Reader) (File, error) {
	if _, _, err := s.mine(chat, u); err != nil {
		return File{}, err
	}
	name, ok := fileName(name)
	if !ok || size < 0 {
		return File{}, errBadRequest
	}
	if err := s.room(size); err != nil {
		return File{}, err
	}
	if s.opts.Hold != nil {
		done, err := s.opts.Hold(u.ID, size)
		if errors.Is(err, quota.ErrFull) {
			return File{}, errQuota
		} else if err != nil {
			return File{}, err
		}
		defer done()
	}
	f := File{ID: newID(), Name: name, Size: size}
	if shownTypes[claimed] {
		f.Type = claimed
	}
	if err := save(s.path(f.ID), body, size); err != nil {
		return File{}, err
	}
	if err := s.store.AddFile(f, chat, u.ID, s.now()); err != nil {
		return File{}, errors.Join(err, os.Remove(s.path(f.ID)))
	}
	return f, nil
}

// save writes exactly size bytes to path, or nothing.
func save(path string, body io.Reader, size int64) (err error) {
	out, err := os.OpenFile(path+partial, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600)
	if err != nil {
		return err
	}
	defer func() {
		if err != nil {
			_ = os.Remove(path + partial)
		}
	}()
	n, err := io.Copy(out, io.LimitReader(body, size+1))
	if e := out.Close(); err == nil {
		err = e
	}
	if err == nil && n != size {
		err = errBadRequest
	}
	if err != nil {
		return err
	}
	return os.Rename(path+partial, path)
}

func (s *Service) dropFile(id string) {
	err := s.store.DeleteFile(id)
	if e := os.Remove(s.path(id)); e != nil && !errors.Is(e, os.ErrNotExist) {
		err = errors.Join(err, e)
	}
	if err != nil {
		s.opts.Log.Warnw("File not deleted", "file", id, "error", err)
	}
}

// dropUnsent deletes files that were uploaded but never sent.
func (s *Service) dropUnsent() {
	ids, err := s.store.UnsentFiles(s.now().Add(-unsentAge))
	if err != nil {
		s.opts.Log.Warnw("Could not look for unsent files", "error", err)
	}
	for _, id := range ids {
		s.dropFile(id)
	}
}

// discard deletes a file that u uploaded and decided not to send.
func (s *Service) discard(id string, u *auth.User) error {
	_, _, by, message, err := s.store.File(id)
	if err != nil {
		return err
	}
	if by != u.ID || message != 0 {
		return ErrNotFound
	}
	s.dropFile(id)
	return nil
}

// seen returns a file from a message u can read, or that u uploaded.
func (s *Service) seen(id string, u *auth.User) (File, error) {
	f, chat, by, message, err := s.store.File(id)
	if err != nil {
		return f, err
	}
	_, me, err := s.mine(chat, u)
	if err != nil {
		return f, err
	}
	if message == 0 && by != u.ID || message != 0 && message <= me.From {
		return f, ErrNotFound
	}
	return f, nil
}

// linked returns the file a link is for.
func (s *Service) linked(link string) (File, error) {
	id, ok := s.links.ID(link, s.now())
	if !ok {
		return File{}, ErrNotFound
	}
	f, _, _, _, err := s.store.File(id)
	return f, err
}
