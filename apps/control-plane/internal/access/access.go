// Package access decides which computers a panel user may use and manage, and
// who may send signaling messages to whom (ADR-016).
//
// It asks the stores every time. A token says who somebody is, never what they
// may do: rights end when an admin takes them away, not when a token expires.
//
// Rights come from an account's own company, or as a permission from another
// one (sharing.go, ADR-017). A permission lets somebody connect to a computer
// and nothing else.
package access

import (
	"errors"
	"net/http"
	"strings"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/companies"
	"uzek.local/control-plane/internal/node"
	"uzek.local/control-plane/internal/quota"
	"uzek.local/control-plane/internal/sharing"
)

// Guard answers for the accounts and computers of one server.
type Guard struct {
	Users     *auth.UserStore
	Nodes     *node.Registry
	Companies *companies.Store
	Sharing   *sharing.Store
	// Quota limits the companies of those who signed up. Nil: it does not.
	Quota *quota.Quota
	// NodesSignal lets computers send signaling messages to each other. Only
	// for development without an enrollment key: the test page is a "computer".
	NodesSignal bool
	// Moved is called after a computer was put in another company.
	Moved func(nodeID string)
	// Shared is called after permissions or requests changed: who may connect
	// to nodes may be somebody else now, and users see something new.
	Shared func(nodes, users []string)
	// Closed is called after the company of somebody who signed up was deleted.
	Closed func(company string)
	Log    *zap.SugaredLogger
}

// owns reports whether a computer of this company is an account's to use
// without anybody's permission. Who runs the server uses the computers of
// every company they made, but not of those who signed up on their own.
func (g *Guard) owns(u *auth.User, nodeID, company string) bool {
	return u.MayUse(nodeID, company) && (u.Company == company || !g.Companies.SignedUp(company))
}

// MayUse reports whether a computer is a user's: of their company and theirs
// to use. It gives everything but what only admins may do.
func (g *Guard) MayUse(userID, nodeID string) bool {
	u, ok := g.Users.Get(userID)
	if !ok {
		return false
	}
	company, ok := g.Nodes.Company(nodeID)
	return ok && g.owns(u, nodeID, company)
}

// MayConnect reports whether a user may see and connect to a computer: it is
// theirs, or they have a permission for it.
func (g *Guard) MayConnect(userID, nodeID string) bool {
	u, ok := g.Users.Get(userID)
	if !ok {
		return false
	}
	company, ok := g.Nodes.Company(nodeID)
	if !ok {
		return false
	}
	if g.owns(u, nodeID, company) {
		return true
	}
	_, ok = g.grantFor(u, nodeID, company, g.Sharing.Grants())
	return ok
}

// UsersOf lists the accounts that may connect to a computer now.
func (g *Guard) UsersOf(nodeID string) []string {
	ids := []string{}
	company, ok := g.Nodes.Company(nodeID)
	if !ok {
		return ids
	}
	grants := g.Sharing.Grants()
	for _, u := range g.Users.List() {
		if g.owns(u, nodeID, company) {
			ids = append(ids, u.ID)
		} else if _, ok := g.grantFor(u, nodeID, company, grants); ok {
			ids = append(ids, u.ID)
		}
	}
	return ids
}

// SameCompany reports whether two computers belong to the same company.
func (g *Guard) SameCompany(a, b string) bool {
	of, ok := g.Nodes.Company(a)
	other, ok2 := g.Nodes.Company(b)
	return ok && ok2 && of == other
}

// userPrefix starts the signaling address of a panel user's connection:
// "user:<account>:<socket>". No computer may have an ID like that.
const userPrefix = "user:"

// Address is the signaling address of one connection of a panel user.
func Address(userID, socketID string) string { return userPrefix + userID + ":" + socketID }

// UserOf returns the account of a signaling address, false for a computer's.
func UserOf(address string) (string, bool) {
	rest, ok := strings.CutPrefix(address, userPrefix)
	id, _, _ := strings.Cut(rest, ":")
	return id, ok
}

// MaySignal reports whether a signaling message may go from one address to
// another. Who can signal a computer can open its screen, so this is what
// keeps a user to their computers.
func (g *Guard) MaySignal(from, to string) bool {
	sender, fromUser := UserOf(from)
	receiver, toUser := UserOf(to)
	switch {
	case fromUser && toUser:
		return false
	case fromUser:
		return g.MayConnect(sender, to)
	case toUser:
		return g.MayConnect(receiver, from)
	}
	return g.NodesSignal && g.SameCompany(from, to)
}

// User returns the account a request comes from.
func (g *Guard) User(c *gin.Context) (*auth.User, bool) {
	return g.Users.Get(c.GetString(auth.CtxUserID))
}

// Visible reports whether a computer is the caller's of a request.
func (g *Guard) Visible(c *gin.Context, nodeID string) bool {
	return g.MayUse(c.GetString(auth.CtxUserID), nodeID)
}

// Caller is the caller of a request, for the enrollment routes.
func (g *Guard) Caller(c *gin.Context) node.Caller {
	u, ok := g.User(c)
	if !ok || !u.Manages(u.Company) {
		return node.Caller{}
	}
	return node.Caller{Email: u.Email, Company: u.Company, Others: func(company string) bool {
		return u.Operator() && !g.Companies.SignedUp(company)
	}}
}

func refuse(c *gin.Context, status int, code, msg string) {
	c.AbortWithStatusJSON(status, gin.H{"error": msg, "code": code})
}

// UseNode lets a request about the computer :id through if its caller may use
// that computer. To anybody else there is no such computer.
func (g *Guard) UseNode(c *gin.Context) {
	if !g.Visible(c, c.Param("id")) {
		refuse(c, http.StatusNotFound, "node_not_found", "node not found")
	}
}

// ManageNode is UseNode for what only who manages the computer may do.
func (g *Guard) ManageNode(c *gin.Context) {
	if g.UseNode(c); c.IsAborted() {
		return
	}
	u, _ := g.User(c)
	if company, ok := g.Nodes.Company(c.Param("id")); u == nil || !ok || !u.Manages(company) {
		refuse(c, http.StatusForbidden, "not_admin", "only an admin may do this")
	}
}

// Managers lets admins through: of the server, or of their company.
func (g *Guard) Managers(c *gin.Context) {
	if u, ok := g.User(c); !ok || !u.Manages(u.Company) {
		refuse(c, http.StatusForbidden, "not_admin", "only an admin may do this")
	}
}

// Operators lets through who runs the server.
func (g *Guard) Operators(c *gin.Context) {
	if u, ok := g.User(c); !ok || !u.Operator() {
		refuse(c, http.StatusForbidden, "not_operator", "only who runs the server may do this")
	}
}

type companyJSON struct {
	companies.Company
	Accounts  int `json:"accounts"`
	Computers int `json:"computers"`
	// Limits and Storage, what is used of it in bytes, are told to a member
	// about their own company.
	Limits  *limitsJSON `json:"limits,omitempty"`
	Storage *int64      `json:"storage,omitempty"`
}

type limitsJSON struct {
	Computers int   `json:"computers"`
	Accounts  int   `json:"accounts"`
	Storage   int64 `json:"storage"`
}

func (g *Guard) view(c companies.Company) companyJSON {
	return companyJSON{Company: c, Accounts: g.accountsIn(c.ID), Computers: len(g.Nodes.InCompany(c.ID))}
}

// limited adds a company's limits, if it has any.
func (g *Guard) limited(v companyJSON) companyJSON {
	if g.Quota == nil {
		return v
	}
	l, ok := g.Quota.Of(v.ID)
	if !ok {
		return v
	}
	v.Limits = &limitsJSON{l.Computers, l.Accounts, l.Storage}
	used, err := g.Quota.Used(v.ID)
	if err != nil {
		g.Log.Errorw("Could not count what a company stores", "company", v.ID, "error", err)
		return v
	}
	v.Storage = &used
	return v
}

func (g *Guard) accountsIn(company string) int {
	n := 0
	for _, u := range g.Users.List() {
		if u.Company == company {
			n++
		}
	}
	return n
}

// RegisterCompanyRoutes mounts the companies on users, a group that only lets
// panel users in:
//
//	GET    /companies            the caller's own, or all for who runs the server
//	POST   /companies            {name}
//	PUT    /companies/:id        {name}
//	DELETE /companies/:id        an empty one
//	PUT    /nodes/:id/company    {company}: move a computer
//
// All but the first are for who runs the server.
func (g *Guard) RegisterCompanyRoutes(users gin.IRouter) {
	fail := func(c *gin.Context, err error) {
		for _, known := range []struct {
			err    error
			status int
			code   string
		}{
			{companies.ErrNoStorage, http.StatusConflict, "storage_required"},
			{companies.ErrNotFound, http.StatusNotFound, "company_not_found"},
			{companies.ErrBadName, http.StatusBadRequest, "bad_name"},
			{companies.ErrNameTaken, http.StatusConflict, "name_taken"},
			{companies.ErrTooMany, http.StatusConflict, "too_many"},
			{companies.ErrMain, http.StatusConflict, "main_company"},
			{companies.ErrInUse, http.StatusConflict, "company_in_use"},
			{node.ErrNodeNotFound, http.StatusNotFound, "node_not_found"},
		} {
			if errors.Is(err, known.err) {
				refuse(c, known.status, known.code, known.err.Error())
				return
			}
		}
		g.Log.Errorw("Company change failed", "error", err)
		refuse(c, http.StatusInternalServerError, "storage", "database error")
	}

	users.GET("/companies", func(c *gin.Context) {
		u, ok := g.User(c)
		if !ok {
			refuse(c, http.StatusUnauthorized, "unknown_user", "user no longer exists")
			return
		}
		list := []companyJSON{}
		for _, company := range g.Companies.List() {
			switch {
			case u.Company == company.ID:
				list = append(list, g.limited(g.view(company)))
			case u.Operator():
				list = append(list, g.view(company))
			}
		}
		c.JSON(http.StatusOK, gin.H{"companies": list, "can_manage": u.Operator(), "available": g.Companies.CanStore()})
	})

	operate := users.Group("", g.Operators)
	name := func(c *gin.Context) (string, bool) {
		var req struct {
			Name string `json:"name"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			refuse(c, http.StatusBadRequest, "bad_request", "invalid request body")
			return "", false
		}
		return req.Name, true
	}

	operate.POST("/companies", func(c *gin.Context) {
		name, ok := name(c)
		if !ok {
			return
		}
		by, _ := g.User(c)
		company, err := g.Companies.Add(name, by.Email)
		if err != nil {
			fail(c, err)
			return
		}
		g.Log.Infow("Company added", "company", company.ID, "by", by.ID)
		c.JSON(http.StatusCreated, gin.H{"company": g.view(company)})
	})

	operate.PUT("/companies/:id", func(c *gin.Context) {
		name, ok := name(c)
		if !ok {
			return
		}
		company, err := g.Companies.Rename(c.Param("id"), name)
		if err != nil {
			fail(c, err)
			return
		}
		c.JSON(http.StatusOK, gin.H{"company": g.view(company)})
	})

	operate.DELETE("/companies/:id", func(c *gin.Context) {
		by, _ := g.User(c)
		if err := g.removeCompany(c.Param("id"), by.Email); err != nil {
			fail(c, err)
			return
		}
		g.Log.Infow("Company deleted", "company", c.Param("id"), "by", by.ID)
		c.JSON(http.StatusOK, gin.H{"ok": true})
	})

	operate.PUT("/nodes/:id/company", func(c *gin.Context) {
		var req struct {
			Company string `json:"company" binding:"required"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			refuse(c, http.StatusBadRequest, "bad_request", "company required")
			return
		}
		by, _ := g.User(c)
		if err := g.move(c.Param("id"), req.Company, by.Email); err != nil {
			fail(c, err)
			return
		}
		c.JSON(http.StatusOK, gin.H{"company": req.Company})
	})
}

// removeCompany deletes a company nobody and nothing is in. Its unused
// enrollment keys end with it.
func (g *Guard) removeCompany(id, by string) error {
	g.Companies.Edit.Lock()
	defer g.Companies.Edit.Unlock()
	if id != companies.Main && (g.accountsIn(id) > 0 || len(g.Nodes.InCompany(id)) > 0) {
		return companies.ErrInUse
	}
	if !g.Users.CanStore() {
		return companies.ErrNoStorage // the saved accounts were not loaded: some may be in it
	}
	signedUp := g.Companies.SignedUp(id)
	if err := g.Companies.Remove(id); err != nil {
		return err
	}
	if signedUp && g.Closed != nil {
		g.Closed(id)
	}
	if err := g.Sharing.ForgetCompany(id); err != nil {
		g.Log.Errorw("Could not delete the permissions of a deleted company", "company", id, "error", err)
	}
	// A key left over would be refused anyway: its company is gone.
	keys, err := g.Nodes.Keys()
	for _, k := range keys {
		if g.Companies.OfKey(k.ID) == id {
			_, e := g.Nodes.RevokeKey(k.ID, by)
			err = errors.Join(err, e)
		}
	}
	if err != nil {
		g.Log.Warnw("Could not revoke the keys of a deleted company", "company", id, "error", err)
	}
	return nil
}

func (g *Guard) move(nodeID, company, by string) error {
	g.Companies.Edit.Lock()
	defer g.Companies.Edit.Unlock()
	from, ok := g.Nodes.Company(nodeID)
	if !ok || g.Companies.SignedUp(from) {
		return node.ErrNodeNotFound // nobody takes the computers of who signed up
	}
	if from == company {
		return nil
	}
	if err := g.Nodes.Move(nodeID, company, by); err != nil {
		return err
	}
	g.Forget(nodeID)
	if g.Moved != nil {
		g.Moved(nodeID)
	}
	return nil
}

// Forget takes a computer that was deleted or moved out of what accounts may
// use, and ends the permissions for it and of who uses it. Should that fail
// nothing opens up: rights only count within a company.
func (g *Guard) Forget(nodeID string) {
	if err := g.Users.ForgetComputer(nodeID); err != nil {
		g.Log.Errorw("Could not take a computer out of the accounts' rights", "nodeID", nodeID, "error", err)
	}
	_, moved := g.Nodes.Company(nodeID)
	g.forgetShared(sharing.Node(nodeID), moved)
}
