package auth

// Leaving (ADR-017): somebody who signed up deletes their own account, without
// asking anybody. The last account of a company takes the company and its
// computers with it (internal/access).

import (
	"net/http"
	"slices"

	"github.com/gin-gonic/gin"
)

// mayLeave says why an account cannot delete itself; "" when it can. others are
// the accounts of its company besides it.
func (s *signIns) mayLeave(u *User, others []*User) string {
	switch {
	case u.Builtin:
		return "builtin_account"
	case s.companies == nil || !s.companies.SignedUp(u.Company):
		// The accounts of a company the server's admin made are theirs to manage.
		return "not_member"
	case !s.users.CanStore():
		return "storage_required"
	case len(others) > 0 && u.Role == RoleCompanyAdmin && !slices.ContainsFunc(others, func(o *User) bool { return o.Role == RoleCompanyAdmin }):
		// Nobody could manage what is left.
		return "last_admin"
	}
	return ""
}

// colleagues returns the other accounts of u's company.
func (s *UserStore) colleagues(u *User) []*User {
	return slices.DeleteFunc(s.List(), func(o *User) bool { return o.ID == u.ID || o.Company != u.Company })
}

func refuseLeaving(c *gin.Context, code string) {
	status, text := http.StatusForbidden, "this account is managed by the admin of the server"
	switch code {
	case "builtin_account":
		status, text = http.StatusConflict, "this account is defined on the server and cannot be deleted here"
	case "storage_required":
		status, text = http.StatusConflict, ErrNoStorage.Error()
	case "last_admin":
		status, text = http.StatusConflict, "make somebody else an admin of your company, or delete the other accounts first"
	}
	c.JSON(status, gin.H{"error": text, "code": code})
}

func goodbyeMail() (subject, text string) {
	return "Uzak Ekran hesabınız silindi",
		"Merhaba,\n\nUzak Ekran hesabınız, şifresi girilerek panelden silindi.\n\nBunu siz yapmadıysanız sunucuyu işletene hemen haber verin." + signature
}

// leaveRoutes mounts, for who is signed in:
//
//	GET  /auth/account         {deletable, reason, last, computers}
//	POST /auth/account/delete  {password, code}
//
// The first tells what deleting would do: last is true for the only account of
// its company, whose computers go with it.
func (s *signIns) leaveRoutes(g *gin.RouterGroup) {
	r := g.Group("/auth/account", s.m.GinMiddleware(), RequireKind(KindUser, KindMeeting))

	caller := func(c *gin.Context) (*User, bool) {
		u, ok := s.users.Get(c.GetString(CtxUserID))
		if !ok {
			c.JSON(http.StatusUnauthorized, gin.H{"error": "user no longer exists"})
		}
		return u, ok
	}

	r.GET("", func(c *gin.Context) {
		u, ok := caller(c)
		if !ok {
			return
		}
		others := s.users.colleagues(u)
		reason := s.mayLeave(u, others)
		last := len(others) == 0
		answer := gin.H{"deletable": reason == "", "reason": reason, "last": last}
		if last && reason == "" && s.computers != nil {
			answer["computers"] = s.computers(u.Company)
		}
		c.JSON(http.StatusOK, answer)
	})

	r.POST("/delete", func(c *gin.Context) {
		u, ok := caller(c)
		if !ok {
			return
		}
		if reason := s.mayLeave(u, s.users.colleagues(u)); reason != "" {
			refuseLeaving(c, reason)
			return
		}
		var req struct {
			Password string `json:"password"`
			Code     string `json:"code"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": "invalid request body", "code": "bad_request"})
			return
		}
		// Before anything is counted: a panel that did not know of the second step
		// asks for the code now.
		if u.second != nil && req.Code == "" {
			c.JSON(http.StatusBadRequest, gin.H{"error": "the code of the second step is needed", "code": "code_required"})
			return
		}
		if !s.users.checkOwnPassword(c, u, req.Password) {
			return
		}
		if u.second != nil && !s.checkCode(c, u, req.Code) {
			return
		}

		// Looked at again where no account can be added or changed meanwhile: two
		// admins who leave at once must not both go and leave the rest behind.
		reason, err := func() (string, error) {
			s.companies.Edit.Lock()
			defer s.companies.Edit.Unlock()
			now, ok := s.users.Get(u.ID)
			if !ok {
				return "", ErrNotFound
			}
			u = now
			if reason := s.mayLeave(u, s.users.colleagues(u)); reason != "" {
				return reason, nil
			}
			return "", s.users.Remove(u.ID)
		}()
		switch {
		case reason != "":
			refuseLeaving(c, reason)
			return
		case err != nil:
			s.log.Errorw("Could not delete an account", "account", u.ID, "error", err)
			c.JSON(http.StatusInternalServerError, gin.H{"error": "database error", "code": "storage"})
			return
		}
		if s.removed != nil {
			s.removed(u)
		}
		s.log.Infow("Somebody deleted their own account", "account", u.ID, "company", u.Company, "ip", c.ClientIP())
		if !u.Unverified {
			subject, text := goodbyeMail()
			s.mail.later(s.log, u.Email, subject, text)
		}
		c.JSON(http.StatusOK, gin.H{"ok": true})
	})
}
