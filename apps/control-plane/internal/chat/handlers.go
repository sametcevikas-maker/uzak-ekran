package chat

import (
	"errors"
	"io"
	"mime"
	"net/http"
	"os"
	"strconv"
	"time"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
)

var statuses = []struct {
	err    error
	status int
	code   string
}{
	{ErrNotFound, http.StatusNotFound, "chat_not_found"},
	{errGuest, http.StatusForbidden, "guest"},
	{errBadRequest, http.StatusBadRequest, "bad_request"},
	{errNotYours, http.StatusForbidden, "not_yours"},
	{errAlone, http.StatusConflict, "alone"},
	{errTooLarge, http.StatusRequestEntityTooLarge, "too_large"},
	{errFull, http.StatusInsufficientStorage, "full"},
	{errNoCalls, http.StatusConflict, "no_calls"},
	{errNoCall, http.StatusGone, "call_over"},
}

// RegisterRoutes mounts the API: on g, which has to let in KindUser and
// KindMeeting tokens only, and on public, for what cannot send a token in a
// header. s may be nil: the panel then learns that there is no chat here.
//
//	GET    /chat                            {available, calls, can_start, max_file, secure_url, people, chats}
//	POST   /chat/chats                      {person} or {title, people} -> {chat}
//	PUT    /chat/chats/:id                  {title}
//	POST   /chat/chats/:id/people           {people}
//	DELETE /chat/chats/:id/people/:user     oneself: leaves
//	GET    /chat/chats/:id/messages         ?before= -> {messages, more}
//	POST   /chat/chats/:id/messages         {text, files} -> {message}
//	PUT    /chat/chats/:id/read             {message}
//	POST   /chat/chats/:id/files            ?name=, the body is the file -> {file}
//	DELETE /chat/files/:id                  one that was not sent
//	POST   /chat/files/:id/link             -> {link}
//	PUT    /chat/messages/:id               {text} -> {message}
//	DELETE /chat/messages/:id
//	POST   /chat/chats/:id/call             {video} -> {meeting}
//	POST   /chat/chats/:id/call/answer      -> {meeting}
//	POST   /chat/chats/:id/call/decline
//	POST   /chat/chats/:id/call/end
//	GET    /chat/live                       public: the socket (ServeSocket)
//	GET    /chat/open/:link/:name           public: a file. ?download=1 to save it
func (s *Service) RegisterRoutes(g, public gin.IRoutes) {
	if s == nil {
		g.GET("/chat", func(c *gin.Context) {
			c.JSON(http.StatusOK, gin.H{"available": false, "people": []personView{}, "chats": []chatView{}})
		})
		return
	}
	g.GET("/chat", s.as(s.overview))
	g.POST("/chat/chats", s.as(s.start))
	g.PUT("/chat/chats/:id", s.as(s.renameGroup))
	g.POST("/chat/chats/:id/people", s.as(s.addMembers))
	g.DELETE("/chat/chats/:id/people/:user", s.as(s.removeMember))
	g.GET("/chat/chats/:id/messages", s.as(s.listMessages))
	g.POST("/chat/chats/:id/messages", s.as(s.sendMessage))
	g.PUT("/chat/chats/:id/read", s.as(s.setRead))
	g.POST("/chat/chats/:id/files", s.as(s.uploadFile))
	g.DELETE("/chat/files/:id", s.as(s.discardFile))
	g.POST("/chat/files/:id/link", s.as(s.linkFile))
	g.PUT("/chat/messages/:id", s.as(s.editMessage))
	g.DELETE("/chat/messages/:id", s.as(s.deleteMessage))
	g.POST("/chat/chats/:id/call", s.as(s.startCall))
	g.POST("/chat/chats/:id/call/answer", s.as(s.answerCall))
	g.POST("/chat/chats/:id/call/decline", s.as(s.declineCall))
	g.POST("/chat/chats/:id/call/end", s.as(s.endCallNow))
	public.GET("/chat/live", gin.WrapF(s.ServeSocket))
	public.GET("/chat/open/:link/:name", s.openFile)
	public.HEAD("/chat/open/:link/:name", s.openFile)
}

// as runs a handler with the signed-in account, as the store knows it now.
func (s *Service) as(handle func(*gin.Context, *auth.User) error) gin.HandlerFunc {
	return func(c *gin.Context) {
		u, ok := s.users.Get(c.GetString(auth.CtxUserID))
		if !ok {
			c.AbortWithStatusJSON(http.StatusUnauthorized, gin.H{"error": "user no longer exists"})
			return
		}
		if err := handle(c, u); err != nil {
			s.fail(c, err)
		}
	}
}

func (s *Service) fail(c *gin.Context, err error) {
	for _, e := range statuses {
		if errors.Is(err, e.err) {
			c.AbortWithStatusJSON(e.status, gin.H{"code": e.code, "error": e.err.Error()})
			return
		}
	}
	if c.Request.Context().Err() == nil {
		s.opts.Log.Errorw("Chat request failed", "method", c.Request.Method, "path", c.FullPath(), "error", err)
	}
	c.AbortWithStatusJSON(http.StatusInternalServerError, gin.H{"code": "internal", "error": "internal error"})
}

// maxBody is enough for the longest message in any script.
const maxBody = 128 << 10

func read(c *gin.Context, into any) error {
	c.Request.Body = http.MaxBytesReader(c.Writer, c.Request.Body, maxBody)
	if err := c.ShouldBindJSON(into); err != nil {
		return errBadRequest
	}
	return nil
}

func (s *Service) overview(c *gin.Context, u *auth.User) error {
	chats, err := s.chatsOf(u)
	if err != nil {
		return err
	}
	c.JSON(http.StatusOK, gin.H{
		"available": true, "calls": s.opts.Meetings != nil, "can_start": u.Role != auth.RoleMeeting,
		"max_file": s.opts.MaxFile, "secure_url": s.opts.SecureURL, "people": s.people(u), "chats": chats,
	})
	return nil
}

func (s *Service) start(c *gin.Context, u *auth.User) error {
	var req struct {
		Person string   `json:"person"`
		Title  string   `json:"title"`
		People []string `json:"people"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	var made Chat
	var err error
	if req.Person != "" {
		made, err = s.between(u, req.Person)
	} else {
		made, err = s.createGroup(u, req.Title, req.People)
	}
	if err != nil {
		return err
	}
	view, err := s.viewOf(made, u.ID)
	if err != nil {
		return err
	}
	c.JSON(http.StatusOK, gin.H{"chat": view})
	return nil
}

func (s *Service) renameGroup(c *gin.Context, u *auth.User) error {
	var req struct {
		Title string `json:"title"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	return done(c, s.rename(c.Param("id"), u, req.Title))
}

func (s *Service) addMembers(c *gin.Context, u *auth.User) error {
	var req struct {
		People []string `json:"people"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	return done(c, s.addPeople(c.Param("id"), u, req.People))
}

func (s *Service) removeMember(c *gin.Context, u *auth.User) error {
	return done(c, s.removePerson(c.Param("id"), u, c.Param("user")))
}

func done(c *gin.Context, err error) error {
	if err == nil {
		c.Status(http.StatusNoContent)
	}
	return err
}

func (s *Service) listMessages(c *gin.Context, u *auth.User) error {
	before, err := strconv.ParseInt(c.DefaultQuery("before", "0"), 10, 64)
	if err != nil || before < 0 {
		return errBadRequest
	}
	page, more, err := s.messages(c.Param("id"), u, before)
	if err != nil {
		return err
	}
	c.JSON(http.StatusOK, gin.H{"messages": page, "more": more})
	return nil
}

func (s *Service) sendMessage(c *gin.Context, u *auth.User) error {
	var req struct {
		Text  string   `json:"text"`
		Files []string `json:"files"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	m, err := s.say(c.Param("id"), u, req.Text, req.Files)
	if err != nil {
		return err
	}
	c.JSON(http.StatusCreated, gin.H{"message": s.messageView(m)})
	return nil
}

func (s *Service) setRead(c *gin.Context, u *auth.User) error {
	var req struct {
		Message int64 `json:"message"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	return done(c, s.read(c.Param("id"), u, req.Message))
}

// moving keeps a transfer alive as long as it moves: the server's own time
// limits are for ordinary requests.
type moving struct {
	io.Reader
	conn *http.ResponseController
}

func (m moving) Read(p []byte) (int, error) {
	until := time.Now().Add(uploadStall)
	_ = m.conn.SetReadDeadline(until)
	_ = m.conn.SetWriteDeadline(until.Add(uploadStall))
	return m.Reader.Read(p)
}

func (s *Service) uploadFile(c *gin.Context, u *auth.User) error {
	conn := http.NewResponseController(c.Writer)
	f, err := s.upload(c.Param("id"), u, c.Query("name"), c.ContentType(), c.Request.ContentLength, moving{c.Request.Body, conn})
	_ = conn.SetReadDeadline(time.Time{})
	if err != nil {
		return err
	}
	c.JSON(http.StatusCreated, gin.H{"file": f})
	return nil
}

func (s *Service) discardFile(c *gin.Context, u *auth.User) error {
	return done(c, s.discard(c.Param("id"), u))
}

func (s *Service) linkFile(c *gin.Context, u *auth.User) error {
	f, err := s.seen(c.Param("id"), u)
	if err != nil {
		return err
	}
	c.JSON(http.StatusOK, gin.H{"link": s.link(f.ID)})
	return nil
}

// openFile serves a file to whoever has a link. What people upload is served
// from the panel's own address, so nothing in it may run there.
func (s *Service) openFile(c *gin.Context) {
	f, err := s.linked(c.Param("link"))
	if err != nil {
		s.fail(c, err)
		return
	}
	in, err := os.Open(s.path(f.ID))
	if err != nil {
		s.fail(c, err)
		return
	}
	defer in.Close()
	h := c.Writer.Header()
	h.Set("X-Content-Type-Options", "nosniff")
	h.Set("Content-Security-Policy", "default-src 'none'; img-src 'self'; media-src 'self'; style-src 'unsafe-inline'; sandbox")
	h.Set("Cache-Control", "private, max-age=21600")
	h.Set("ETag", `"`+f.ID+`"`)
	disposition := "inline"
	if f.Type == "" || c.Query("download") != "" {
		disposition = "attachment"
	}
	h.Set("Content-Disposition", mime.FormatMediaType(disposition, map[string]string{"filename": f.Name}))
	h.Set("Content-Type", "application/octet-stream")
	if f.Type != "" {
		h.Set("Content-Type", f.Type)
	}
	http.ServeContent(slow{c.Writer, http.NewResponseController(c.Writer)}, c.Request, "", time.Time{}, in)
}

// slow gives a download as long as it needs while it moves.
type slow struct {
	http.ResponseWriter
	conn *http.ResponseController
}

func (w slow) Write(p []byte) (int, error) {
	// A paused player stops reading. When this runs out it asks again from where it was.
	_ = w.conn.SetWriteDeadline(time.Now().Add(5 * time.Minute))
	return w.ResponseWriter.Write(p)
}

func (s *Service) editMessage(c *gin.Context, u *auth.User) error {
	id, err := strconv.ParseInt(c.Param("id"), 10, 64)
	if err != nil {
		return ErrNotFound
	}
	var req struct {
		Text string `json:"text"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	m, err := s.edit(id, u, req.Text)
	if err != nil {
		return err
	}
	c.JSON(http.StatusOK, gin.H{"message": s.messageView(m)})
	return nil
}

func (s *Service) deleteMessage(c *gin.Context, u *auth.User) error {
	id, err := strconv.ParseInt(c.Param("id"), 10, 64)
	if err != nil {
		return ErrNotFound
	}
	return done(c, s.unsay(id, u))
}

func (s *Service) startCall(c *gin.Context, u *auth.User) error {
	var req struct {
		Video bool `json:"video"`
	}
	if err := read(c, &req); err != nil {
		return err
	}
	meeting, err := s.call(c.Param("id"), u, req.Video)
	if err == nil {
		c.JSON(http.StatusOK, gin.H{"meeting": meeting})
	}
	return err
}

func (s *Service) answerCall(c *gin.Context, u *auth.User) error {
	meeting, err := s.answer(c.Param("id"), u)
	if err == nil {
		c.JSON(http.StatusOK, gin.H{"meeting": meeting})
	}
	return err
}

func (s *Service) declineCall(c *gin.Context, u *auth.User) error {
	return done(c, s.decline(c.Param("id"), u))
}

func (s *Service) endCallNow(c *gin.Context, u *auth.User) error {
	return done(c, s.hangUp(c.Param("id"), u))
}
