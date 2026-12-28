package meetings

import (
	"cmp"
	"context"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"sync"
	"time"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/disk"
	"uzek.local/control-plane/internal/links"
	"uzek.local/control-plane/internal/recorder"
)

const (
	// recorderName begins the recorder's identity in a room. No account has it.
	recorderName = "recorder"

	maxRecording = 8 * time.Hour
	// keepFree is how much of the disk a recording leaves alone.
	keepFree = 2 << 30

	// endInterrupted is why a recording ended that the control plane was
	// restarted in the middle of.
	endInterrupted = "interrupted"
)

// Recording is a recorded meeting. It is kept as two files of its own, the
// video and a description, so that it outlives the meeting it is of.
type Recording struct {
	ID       string `json:"id"`
	Meeting  string `json:"meeting"`
	Title    string `json:"title"`
	HostID   string `json:"host_id"`
	HostName string `json:"host_name"`
	// Company is the host's at the time. Missing in recordings from before it
	// was kept: those go with the host.
	Company string `json:"company,omitempty"`
	// Call is true for a call of the chat. It belongs to both sides, and is
	// nobody else's business, not even an admin's.
	Call bool `json:"call,omitempty"`
	// People may watch it: they were invited or in the meeting.
	People    []string  `json:"people"`
	StartedAt time.Time `json:"started_at"`
	LengthMs  int64     `json:"length_ms"`
	Size      int64     `json:"size"`
	// End is why it ended (recorder.End...), "" while it goes on.
	End     string            `json:"end"`
	Moments []recorder.Moment `json:"moments,omitempty"`
}

// running is a recording under way (recorder.Recording).
type running interface {
	Stop()
	Done() <-chan struct{}
	Result() recorder.Result
}

// archive is the recordings of a server.
type archive struct {
	dir    string
	links  *links.Signer
	record func(context.Context, recorder.Options) (running, error)
	free   func(dir string) (uint64, error)

	starting sync.Mutex // held while one is started
	mu       sync.Mutex
	all      map[string]*Recording // by id; replaced, never changed
	running  map[string]running    // by meeting
	current  map[string]string     // meeting -> id of its running recording
	closed   map[string]bool       // companies whose recordings are deleted
	watching sync.WaitGroup
}

var recordingID = regexp.MustCompile(`^[0-9a-f]{20}$`)

func (a *archive) video(id string) string       { return filepath.Join(a.dir, id+".webm") }
func (a *archive) description(id string) string { return filepath.Join(a.dir, id+".json") }

// openArchive reads the recordings in dir, and finishes what a crash cut off.
func (s *Service) openArchive(dir string) error {
	if err := os.MkdirAll(dir, 0o700); err != nil {
		return err
	}
	signer, err := links.New()
	if err != nil {
		return err
	}
	a := &archive{
		dir: dir, links: signer, free: disk.Free,
		record: func(ctx context.Context, o recorder.Options) (running, error) { return recorder.Start(ctx, o) },
		all:    map[string]*Recording{}, running: map[string]running{}, current: map[string]string{}, closed: map[string]bool{},
	}
	entries, err := os.ReadDir(dir)
	if err != nil {
		return err
	}
	for _, e := range entries {
		id, ok := strings.CutSuffix(e.Name(), ".json")
		if !ok || !recordingID.MatchString(id) {
			continue
		}
		var r Recording
		b, err := os.ReadFile(a.description(id))
		if err == nil {
			err = json.Unmarshal(b, &r)
		}
		if err != nil || r.ID != id {
			s.opts.Log.Warnw("Skipping a recording whose description cannot be read", "recording", id, "error", err)
			continue
		}
		if r.End == "" {
			length, err := recorder.Finish(a.video(id))
			if err != nil {
				s.opts.Log.Warnw("A recording that was cut off cannot be saved", "recording", id, "error", err)
				a.forget(id)
				continue
			}
			r.End, r.LengthMs = endInterrupted, length.Milliseconds()
			if err := a.save(&r); err != nil {
				return err
			}
			s.opts.Log.Infow("Saved a recording that was cut off", "recording", id, "length", length)
		}
		a.all[id] = &r
	}
	s.archive = a
	return nil
}

// save writes a recording's description, with the size its video has now.
func (a *archive) save(r *Recording) error {
	if info, err := os.Stat(a.video(r.ID)); err == nil {
		r.Size = info.Size()
	}
	b, err := json.Marshal(r)
	if err != nil {
		return err
	}
	temporary := a.description(r.ID) + ".tmp"
	if err := os.WriteFile(temporary, b, 0o600); err != nil {
		return err
	}
	return os.Rename(temporary, a.description(r.ID))
}

// forget deletes a recording's files.
func (a *archive) forget(id string) error {
	err := os.Remove(a.video(id))
	if errors.Is(err, os.ErrNotExist) {
		err = nil
	}
	return errors.Join(err, os.Remove(a.description(id)))
}

func (a *archive) full() bool {
	left, err := a.free(a.dir)
	return err == nil && left < keepFree
}

// Stored returns what the recordings of a company take, in bytes. hosts are its
// accounts.
func (s *Service) Stored(company string, hosts []string) (int64, error) {
	if s == nil || s.archive == nil {
		return 0, nil
	}
	a := s.archive
	a.mu.Lock()
	defer a.mu.Unlock()
	var size int64
	for id, r := range a.all {
		if r.Company != company && (r.Company != "" || !slices.Contains(hosts, r.HostID)) {
			continue
		}
		size += r.Size
		if r.End == "" { // it still grows
			if info, err := os.Stat(a.video(id)); err == nil {
				size += info.Size() - r.Size
			}
		}
	}
	return size, nil
}

// recording tells whether a meeting is being recorded.
func (s *Service) recording(meeting string) bool {
	if s.archive == nil {
		return false
	}
	s.archive.mu.Lock()
	defer s.archive.mu.Unlock()
	return s.archive.running[meeting] != nil
}

// mayRecord tells whether u starts and stops recording: the host, and in a
// call, which has none, both sides.
func (s *Service) mayRecord(m Meeting, u *auth.User) bool {
	_, isCall, allowed := s.callOf(m.ID, u.ID)
	return s.hosts(m, u) || isCall && allowed
}

// startRecording records a meeting that u is in. Everybody in it is told by
// LiveKit, which says so of a room with a recorder in it.
func (s *Service) startRecording(ctx context.Context, m Meeting, u *auth.User) error {
	a := s.archive
	if a == nil {
		return errNoRecordings
	}
	if !s.mayRecord(m, u) {
		return errNotHost
	}
	if err := s.mayEnter(m, u.ID); err != nil {
		return err
	}
	here, err := s.Present(ctx, m.ID)
	if err != nil {
		return errMedia
	}
	if !here[u.ID] {
		return errNotJoined
	}

	a.starting.Lock()
	defer a.starting.Unlock()
	if s.recording(m.ID) {
		return nil
	}
	if a.full() {
		return errDiskFull
	}
	// A recording is the host's, whoever starts it.
	overQuota := func() bool { return s.opts.QuotaFull != nil && s.opts.QuotaFull(m.HostID) }
	if overQuota() {
		return errQuota
	}
	random := make([]byte, 10)
	if _, err := rand.Read(random); err != nil {
		return err
	}
	id := hex.EncodeToString(random)
	_, isCall, _ := s.callOf(m.ID, u.ID)
	company := u.Company
	if host, ok := s.users.Get(m.HostID); ok {
		company = host.Company
	}
	// From here on, whoever comes in or is put out is taken into account.
	a.mu.Lock()
	a.all[id] = &Recording{
		ID: id, Meeting: m.ID, Title: m.Title, HostID: m.HostID, HostName: m.HostName, Company: company, Call: isCall,
		People: []string{u.ID}, StartedAt: s.now().UTC().Truncate(time.Second),
	}
	a.current[m.ID] = id
	a.mu.Unlock()
	drop := func() {
		a.mu.Lock()
		defer a.mu.Unlock()
		delete(a.all, id)
		delete(a.current, m.ID)
		if err := a.forget(id); err != nil && !errors.Is(err, os.ErrNotExist) {
			s.opts.Log.Warnw("Could not delete an empty recording", "recording", id, "error", err)
		}
	}
	if err := s.invite(m.ID, id); err != nil {
		drop()
		return err
	}
	run, err := a.record(ctx, recorder.Options{
		LiveKitURL: s.media.base, Path: a.video(id), MaxLength: maxRecording, Full: func() bool { return a.full() || overQuota() }, Log: s.opts.Log,
		Token: func() (string, error) { return s.media.recorderToken(m.ID, id, s.now()) },
	})
	if err != nil {
		s.opts.Log.Errorw("Recording did not start", "meeting", m.ID, "error", err)
		drop()
		return errMedia
	}
	a.mu.Lock()
	a.running[m.ID] = run
	a.watching.Add(1)
	a.mu.Unlock()
	s.opts.Log.Infow("Recording started", "meeting", m.ID, "recording", id, "by", u.ID)
	go s.keep(m.ID, id, run)
	return nil
}

// invite lets everybody of a meeting watch its recording, except whom the
// host has put out.
func (s *Service) invite(meeting, id string) error {
	people, err := s.store.People(meeting)
	if err != nil {
		return err
	}
	a := s.archive
	a.mu.Lock()
	defer a.mu.Unlock()
	s.mu.Lock()
	defer s.mu.Unlock()
	r := *a.all[id]
	r.People = slices.DeleteFunc(append(people, r.People...), func(user string) bool { return s.isOut(meeting, user) })
	slices.Sort(r.People)
	r.People = slices.Compact(r.People)
	a.all[id] = &r
	return a.save(&r)
}

// keep waits for a recording to end and saves it.
func (s *Service) keep(meeting, id string, run running) {
	a := s.archive
	defer a.watching.Done()
	<-run.Done()
	result := run.Result()

	a.mu.Lock()
	defer a.mu.Unlock()
	delete(a.running, meeting)
	delete(a.current, meeting)
	r := *a.all[id]
	r.LengthMs, r.End, r.Moments = result.Length.Milliseconds(), result.End, result.Moments
	if result.Err != nil {
		s.opts.Log.Errorw("Recording failed", "recording", id, "length", result.Length, "error", result.Err)
	}
	if result.Length == 0 || a.closed[r.Company] { // nothing to watch, or nobody left to
		delete(a.all, id)
		if err := a.forget(id); err != nil {
			s.opts.Log.Warnw("Could not delete an empty recording", "recording", id, "error", err)
		}
		return
	}
	if err := a.save(&r); err != nil {
		s.opts.Log.Errorw("Recording ended but its description is not saved", "recording", id, "error", err)
	}
	a.all[id] = &r
	s.opts.Log.Infow("Recording ended", "recording", id, "why", r.End, "length", result.Length, "size", r.Size)
}

// stopRecording ends a meeting's recording and waits until it is saved.
func (s *Service) stopRecording(ctx context.Context, m Meeting, u *auth.User) error {
	if s.archive == nil {
		return errNoRecordings
	}
	if !s.mayRecord(m, u) {
		return errNotHost
	}
	s.archive.mu.Lock()
	run := s.archive.running[m.ID]
	s.archive.mu.Unlock()
	if run == nil {
		return nil
	}
	s.opts.Log.Infow("Recording stopped", "meeting", m.ID, "by", u.ID)
	run.Stop()
	select {
	case <-run.Done():
		return nil
	case <-ctx.Done():
		return ctx.Err()
	}
}

// watchable changes who may watch a meeting's running recording.
func (s *Service) watchable(meeting, user string, may bool) {
	a := s.archive
	if a == nil {
		return
	}
	a.mu.Lock()
	defer a.mu.Unlock()
	was := a.all[a.current[meeting]]
	if was == nil || slices.Contains(was.People, user) == may {
		return
	}
	r := *was
	r.People = slices.DeleteFunc(slices.Clone(was.People), func(id string) bool { return id == user })
	if may {
		r.People = append(r.People, user)
	}
	if err := a.save(&r); err != nil {
		s.opts.Log.Warnw("Could not save who may watch a recording", "recording", r.ID, "error", err)
	}
	a.all[r.ID] = &r
}

// CompanyClosed deletes the recordings of a company that is gone.
func (s *Service) CompanyClosed(company string) {
	if s == nil || s.archive == nil {
		return
	}
	a := s.archive
	a.mu.Lock()
	defer a.mu.Unlock()
	a.closed[company] = true
	for id, r := range a.all {
		if r.Company != company {
			continue
		}
		if a.current[r.Meeting] == id { // keep deletes it
			if run := a.running[r.Meeting]; run != nil {
				run.Stop()
			}
			continue
		}
		if err := a.forget(id); err != nil {
			s.opts.Log.Errorw("Could not delete a recording of a closed company", "recording", id, "company", company, "error", err)
			continue
		}
		delete(a.all, id)
	}
}

// Close ends the recordings under way and waits until they are saved.
func (s *Service) Close() {
	if s == nil || s.archive == nil {
		return
	}
	s.archive.mu.Lock()
	for _, run := range s.archive.running {
		run.Stop()
	}
	s.archive.mu.Unlock()
	s.archive.watching.Wait()
}

// belongsTo tells whether u may delete a recording: the host, or an admin of the
// company it was made in, wherever the host is by now. What a deleted account
// leaves in a company that the server's own admin made is for that admin too.
func (s *Service) belongsTo(r *Recording, u *auth.User) bool {
	if r.Call {
		return slices.Contains(r.People, u.ID)
	}
	if r.Company == "" {
		return s.leads(r.HostID, u)
	}
	if u.ID == r.HostID || u.Company == r.Company && u.Manages(r.Company) {
		return true
	}
	_, there := s.users.Get(r.HostID)
	return !there && u.Operator() && s.opts.Operated != nil && s.opts.Operated(r.Company)
}

// watched returns a recording that u may watch.
func (s *Service) watched(id string, u *auth.User) (*Recording, error) {
	if s.archive == nil {
		return nil, errNoRecordings
	}
	s.archive.mu.Lock()
	defer s.archive.mu.Unlock()
	r := s.archive.all[id]
	if r == nil || !s.belongsTo(r, u) && !slices.Contains(r.People, u.ID) {
		return nil, errNoRecording
	}
	return r, nil
}

// recordingsFor lists what u may watch, the latest first.
func (s *Service) recordingsFor(u *auth.User) []recordingView {
	out := []recordingView{}
	if s.archive == nil {
		return out
	}
	s.archive.mu.Lock()
	defer s.archive.mu.Unlock()
	for _, r := range s.archive.all {
		if s.belongsTo(r, u) || slices.Contains(r.People, u.ID) {
			out = append(out, s.recordingView(r, u))
		}
	}
	slices.SortFunc(out, func(a, b recordingView) int {
		return cmp.Or(b.Started.Compare(a.Started), cmp.Compare(a.ID, b.ID))
	})
	return out
}

func (s *Service) deleteRecording(id string, u *auth.User) error {
	r, err := s.watched(id, u)
	if err != nil {
		return err
	}
	if !s.belongsTo(r, u) {
		return errNotHost
	}
	a := s.archive
	a.mu.Lock()
	defer a.mu.Unlock()
	if a.current[r.Meeting] == id {
		return errRecording
	}
	if a.all[id] == nil {
		return errNoRecording
	}
	if err := a.forget(id); err != nil {
		return fmt.Errorf("delete a recording: %w", err)
	}
	delete(a.all, id)
	s.opts.Log.Infow("Recording deleted", "recording", id, "by", u.ID)
	return nil
}

// recordingView is a recording as the panel shows it.
type recordingView struct {
	ID        string    `json:"id"`
	Meeting   string    `json:"meeting_id"`
	Title     string    `json:"title"`
	HostName  string    `json:"host_name"`
	Started   time.Time `json:"started_at"`
	LengthMs  int64     `json:"length_ms"`
	Size      int64     `json:"size"`
	End       string    `json:"end"` // "" while it goes on
	Call      bool      `json:"call"`
	CanDelete bool      `json:"can_delete"`
}

func (s *Service) recordingView(r *Recording, u *auth.User) recordingView {
	return recordingView{
		ID: r.ID, Meeting: r.Meeting, Title: r.Title, HostName: r.HostName, Started: r.StartedAt,
		LengthMs: r.LengthMs, Size: r.Size, End: r.End, Call: r.Call, CanDelete: s.belongsTo(r, u),
	}
}
