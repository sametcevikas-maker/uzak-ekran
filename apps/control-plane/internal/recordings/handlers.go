package recordings

import (
	"context"
	"errors"
	"fmt"
	"io"
	"net/http"
	"time"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
)

// RegisterRoutes mounts the API: on use, a group that lets in panel users who may
// use the computer :id; on manage, one for who manages it; on agents, one for
// node tokens; and on public.
//
//	GET    /nodes/:id/recordings             {recordings}: newest first
//	DELETE /nodes/:id/recordings/:recording
//	POST   /nodes/:id/recordings/:recording/link
//	                                         {link}: lets a player read it
//	POST   /recordings/answers/:request      the agent's answer
//	GET    /recordings/play/:link/:name      the video. The name is for the
//	                                         browser: what a download is called
func (s *Service) RegisterRoutes(use, manage, agents, public gin.IRoutes) {
	use.GET("/nodes/:id/recordings", s.listRecordings)
	manage.DELETE("/nodes/:id/recordings/:recording", s.deleteRecording)
	use.POST("/nodes/:id/recordings/:recording/link", s.createLink)
	agents.POST("/recordings/answers/:request", s.takeAnswer)
	public.GET("/recordings/play/:link/:name", s.play)
	public.HEAD("/recordings/play/:link/:name", s.play)
}

func fail(c *gin.Context, status int, code, msg string) {
	c.AbortWithStatusJSON(status, gin.H{"code": code, "error": msg})
}

func (s *Service) failWith(c *gin.Context, err error) {
	code, name := status(err)
	fail(c, code, name, err.Error())
}

// node is the computer a request is about; false when it has been answered.
func (s *Service) node(c *gin.Context) (string, bool) {
	id := c.Param("id")
	meta, ok := s.nodes.Metadata(id)
	if !ok {
		fail(c, http.StatusNotFound, "node_not_found", "node not found")
		return "", false
	}
	if meta[metaRecordings] != "true" {
		fail(c, http.StatusConflict, "not_supported", "this computer's agent cannot record")
		return "", false
	}
	return id, true
}

func (s *Service) listRecordings(c *gin.Context) {
	nodeID, ok := s.node(c)
	if !ok {
		return
	}
	list, err := s.list(c.Request.Context(), nodeID)
	if err != nil {
		s.failWith(c, err)
		return
	}
	c.JSON(http.StatusOK, gin.H{"recordings": list})
}

func (s *Service) deleteRecording(c *gin.Context) {
	nodeID, ok := s.node(c)
	if !ok {
		return
	}
	recording := c.Param("recording")
	if !recordingID.MatchString(recording) {
		s.failWith(c, errNotFound)
		return
	}
	// A panel that gives up does not take a sent request back.
	if _, err := s.ask(context.WithoutCancel(c.Request.Context()), nodeID, request{Op: "delete", Recording: recording}, 0); err != nil {
		s.failWith(c, err)
		return
	}
	s.dropLinks(nodeID, recording)
	s.opts.Log.Infow("Recording deleted", "nodeID", nodeID, "recording", recording)
	c.Status(http.StatusNoContent)
}

func (s *Service) createLink(c *gin.Context) {
	nodeID, ok := s.node(c)
	if !ok {
		return
	}
	list, err := s.list(c.Request.Context(), nodeID)
	if err != nil {
		s.failWith(c, err)
		return
	}
	for _, r := range list {
		if r.ID != c.Param("recording") {
			continue
		}
		id, err := s.addLink(c.GetString(auth.CtxUserID), nodeID, r)
		if err != nil {
			s.failWith(c, err)
			return
		}
		c.JSON(http.StatusOK, gin.H{"link": id})
		return
	}
	s.failWith(c, errNotFound)
}

func (s *Service) takeAnswer(c *gin.Context) {
	q, ok := s.take(c.Param("request"), c.GetString(auth.CtxNodeID))
	if !ok {
		fail(c, http.StatusNotFound, "not_asked", "nobody waits for this answer")
		return
	}
	// A slow upload may take longer than the server's timeout for responses.
	_ = http.NewResponseController(c.Writer).SetWriteDeadline(time.Now().Add(2 * time.Minute))

	var a answer
	switch c.Query("error") {
	case "":
		a.body, a.err = io.ReadAll(http.MaxBytesReader(c.Writer, c.Request.Body, q.limit))
	case "not_found":
		a.err = errNotFound
	default:
		a.err = errAgent
	}
	q.answer <- a
	if a.err != nil && c.Query("error") == "" {
		fail(c, http.StatusBadRequest, "bad_answer", "the answer is cut off or too long")
		return
	}
	c.Status(http.StatusNoContent)
}

func (s *Service) play(c *gin.Context) {
	l, ok := s.useLink(c.Param("link"))
	if !ok {
		fail(c, http.StatusNotFound, "link_expired", "this link has expired")
		return
	}
	h := c.Writer.Header()
	h.Set("Content-Type", l.recording.Type)
	h.Set("X-Content-Type-Options", "nosniff")
	h.Set("Cache-Control", "private, no-store")
	h.Set("ETag", fmt.Sprintf(`"%s-%d"`, l.recording.ID, l.recording.SizeBytes))
	if c.Query("download") != "" {
		h.Set("Content-Disposition", "attachment")
	}
	content := &reader{
		size: l.recording.SizeBytes,
		read: func(offset, length int64) ([]byte, error) {
			// A paused player stops reading. When this runs out it asks again
			// from where it was.
			_ = http.NewResponseController(c.Writer).SetWriteDeadline(time.Now().Add(s.opts.AnswerTimeout + 5*time.Minute))
			if _, ok := s.useLink(c.Param("link")); !ok {
				return nil, errNotFound
			}
			b, err := s.ask(c.Request.Context(), l.nodeID, request{Op: "read", Recording: l.recording.ID, Offset: offset, Length: length}, length)
			if err != nil && !errors.Is(err, context.Canceled) {
				s.opts.Log.Warnw("Could not read a recording", "nodeID", l.nodeID, "recording", l.recording.ID, "offset", offset, "error", err)
			}
			return b, err
		},
	}
	http.ServeContent(c.Writer, c.Request, "", time.Time{}, content)
}

// reader reads a recording from its computer, a block at a time.
type reader struct {
	size   int64
	read   func(offset, length int64) ([]byte, error)
	at     int64  // of the next byte to return
	block  []byte // what was read from there on
	length int64  // of the next block
}

func (r *reader) Read(p []byte) (int, error) {
	if r.at >= r.size {
		return 0, io.EOF
	}
	if len(r.block) == 0 {
		block, err := r.read(r.at, min(r.length, r.size-r.at))
		if err != nil {
			return 0, err
		}
		if len(block) == 0 {
			return 0, io.ErrUnexpectedEOF
		}
		r.block = block
		r.length = min(r.length*2, maxBlock)
	}
	n := copy(p, r.block)
	r.block = r.block[n:]
	r.at += int64(n)
	return n, nil
}

func (r *reader) Seek(offset int64, whence int) (int64, error) {
	switch whence {
	case io.SeekCurrent:
		offset += r.at
	case io.SeekEnd:
		offset += r.size
	}
	if offset < 0 {
		return 0, errors.New("seek before the start")
	}
	r.at, r.block, r.length = offset, nil, firstBlock
	return offset, nil
}
