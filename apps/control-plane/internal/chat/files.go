package chat

import (
	"crypto/hmac"
	"crypto/sha256"
	"encoding/base64"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"time"
	"unicode/utf8"

	"uzek.local/control-plane/internal/auth"
)

const (
	maxFileName = 200 // characters
	unsentAge   = 24 * time.Hour
	linkAge     = 6 * time.Hour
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
	return nil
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

// link lets whoever has it read a file for a while: a picture or a download in
// a page cannot send an access token.
func (s *Service) link(id string) string {
	until := strconv.FormatInt(s.now().Add(linkAge).Unix(), 36)
	return id + "." + until + "." + s.sign(id, until)
}

func (s *Service) sign(id, until string) string {
	mac := hmac.New(sha256.New, s.key)
	mac.Write([]byte(id + "." + until))
	return base64.RawURLEncoding.EncodeToString(mac.Sum(nil))
}

// linked returns the file a link is for.
func (s *Service) linked(link string) (File, error) {
	parts := strings.Split(link, ".")
	if len(parts) != 3 || !utf8.ValidString(link) || !hmac.Equal([]byte(parts[2]), []byte(s.sign(parts[0], parts[1]))) {
		return File{}, ErrNotFound
	}
	until, err := strconv.ParseInt(parts[1], 36, 64)
	if err != nil || s.now().Unix() > until {
		return File{}, ErrNotFound
	}
	f, _, _, _, err := s.store.File(parts[0])
	return f, err
}
