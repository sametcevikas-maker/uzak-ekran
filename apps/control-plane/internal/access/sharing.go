package access

// Permissions between companies (ADR-017). Every computer and every account
// has a number. With somebody else's number a user asks for permission; who
// manages the computer gives it, for some time or until it is taken back.

import (
	"cmp"
	"errors"
	"net/http"
	"slices"
	"strings"
	"time"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/limit"
	"uzek.local/control-plane/internal/node"
	"uzek.local/control-plane/internal/sharing"
)

const (
	// Tries at the numbers of others an account has in an hour. There are
	// 900 million numbers: guessing finds nobody.
	numberTries = 30

	maxHours = 366 * 24
)

// grantFor finds the permission by which an account may connect to a computer
// of another company. One given to a computer is for whoever may use that
// computer without a permission: permissions are not passed on.
func (g *Guard) grantFor(u *auth.User, nodeID, company string, grants []sharing.Grant) (sharing.Grant, bool) {
	var found sharing.Grant
	ok := false
	for _, grant := range grants {
		if !grant.Covers(company, nodeID) || !g.isFor(u, grant.To) {
			continue
		}
		if !ok || lasts(grant, found) {
			found, ok = grant, true
		}
	}
	return found, ok
}

// lasts reports whether a outlives b.
func lasts(a, b sharing.Grant) bool {
	return b.ExpiresAt != nil && (a.ExpiresAt == nil || a.ExpiresAt.After(*b.ExpiresAt))
}

// isFor reports whether what is given to a number is given to this account.
func (g *Guard) isFor(u *auth.User, to sharing.Ref) bool {
	if u.Role == auth.RoleMeeting {
		return false
	}
	if id, ok := to.User(); ok {
		return u.ID == id
	}
	id, _ := to.Node()
	company, ok := g.Nodes.Company(id)
	return ok && g.owns(u, id, company)
}

// decides reports whether an account says who may connect to the computers of
// a company.
func (g *Guard) decides(u *auth.User, company string) bool {
	return u.Manages(company) && (u.Company == company || !g.Companies.SignedUp(company))
}

// companyOf returns the company of an account or a computer.
func (g *Guard) companyOf(ref sharing.Ref) (string, bool) {
	if id, ok := ref.User(); ok {
		u, ok := g.Users.Get(id)
		if !ok || u.Role == auth.RoleMeeting {
			return "", false
		}
		return u.Company, true
	}
	id, _ := ref.Node()
	return g.Nodes.Company(id)
}

func (g *Guard) nodesOf(grants ...sharing.Grant) []string {
	ids := []string{}
	for _, grant := range grants {
		of := []string{grant.Computer}
		if grant.Computer == "" {
			of = g.Nodes.InCompany(grant.Company)
		}
		ids = append(ids, of...)
	}
	slices.Sort(ids)
	return slices.Compact(ids)
}

// peopleOf lists the accounts that see one of the permissions, or a request to
// one of the companies.
func (g *Guard) peopleOf(grants []sharing.Grant, companies ...string) []string {
	ids := []string{}
	for _, u := range g.Users.List() {
		if slices.ContainsFunc(companies, func(c string) bool { return g.decides(u, c) }) ||
			slices.ContainsFunc(grants, func(grant sharing.Grant) bool {
				return g.decides(u, grant.Company) || g.isFor(u, grant.To)
			}) {
			ids = append(ids, u.ID)
		}
	}
	return ids
}

func (g *Guard) tell(nodes, users []string) {
	if g.Shared != nil && len(nodes)+len(users) > 0 {
		g.Shared(nodes, users)
	}
}

// ExpireShared ends the permissions that have run out. Nobody can connect with
// one from the moment it does; this ends the sessions that are open.
func (g *Guard) ExpireShared() {
	gone, err := g.Sharing.Expire()
	if err != nil {
		g.Log.Errorw("Could not delete permissions that ran out", "error", err)
	}
	if len(gone) > 0 {
		g.tell(g.nodesOf(gone...), g.peopleOf(gone))
	}
}

// forgetShared ends the permissions of an account or a computer that is gone
// or, with keepNumber, that has moved.
func (g *Guard) forgetShared(ref sharing.Ref, keepNumber bool) {
	id, isNode := ref.Node()
	ended := []sharing.Grant{}
	for _, grant := range g.Sharing.Grants() {
		if grant.To == ref || isNode && grant.Computer == id {
			ended = append(ended, grant)
		}
	}
	if err := g.Sharing.Forget(ref, keepNumber); err != nil {
		g.Log.Errorw("Could not delete permissions", "of", ref, "error", err)
		return
	}
	g.tell(g.nodesOf(ended...), g.peopleOf(ended))
}

// AccountChanged has to be called after an account got other rights, or was
// deleted (after is nil).
func (g *Guard) AccountChanged(before, after *auth.User) {
	// What was given to the account, or to a computer of its company.
	var nodes []string
	for _, grant := range g.Sharing.Grants() {
		if company, ok := g.companyOf(grant.To); ok && company == before.Company || grant.To == sharing.User(before.ID) {
			nodes = append(nodes, g.nodesOf(grant)...)
		}
	}
	if after == nil {
		g.forgetShared(sharing.User(before.ID), false)
	}
	g.tell(nodes, nil)
	if after == nil {
		g.closeCompany(before)
	}
}

// closeCompany deletes the company of somebody who signed up together with
// their last account: nobody could see or remove its computers any more.
func (g *Guard) closeCompany(last *auth.User) {
	if !g.Companies.SignedUp(last.Company) {
		return
	}
	g.Companies.Edit.Lock()
	empty := g.accountsIn(last.Company) == 0
	g.Companies.Edit.Unlock()
	if !empty {
		return
	}
	for _, id := range g.Nodes.InCompany(last.Company) {
		if err := g.Nodes.Delete(id, last.Email); err != nil && !errors.Is(err, node.ErrNodeNotFound) {
			g.Log.Errorw("Could not delete a computer of a closed company", "nodeID", id, "company", last.Company, "error", err)
		}
	}
	// Refuses if somebody or something has got in meanwhile.
	if err := g.removeCompany(last.Company, last.Email); err != nil {
		g.Log.Errorw("Could not delete a company without accounts", "company", last.Company, "error", err)
	}
}

// Numbers returns the numbers of computers. None on an error: they are only
// shown.
func (g *Guard) numbers(refs ...sharing.Ref) map[sharing.Ref]string {
	if !g.Sharing.Available() {
		return nil
	}
	numbers, err := g.Sharing.Numbers(refs...)
	if err != nil {
		g.Log.Errorw("Could not save new numbers", "error", err)
	}
	return numbers
}

// Number returns the number of a computer, empty when there are none.
func (g *Guard) Number(nodeID string) string {
	return g.numbers(sharing.Node(nodeID))[sharing.Node(nodeID)]
}

// Listed says which computers the caller of GET /nodes sees, and how.
func (g *Guard) Listed(c *gin.Context, nodes []*node.Node) map[string]node.Listed {
	out := map[string]node.Listed{}
	u, ok := g.User(c)
	if !ok {
		return out
	}
	grants, own := g.Sharing.Grants(), []sharing.Ref{}
	for _, n := range nodes {
		company, ok := g.Nodes.Company(n.ID)
		if !ok {
			continue
		}
		if g.owns(u, n.ID, company) {
			out[n.ID] = node.Listed{}
			own = append(own, sharing.Node(n.ID))
		} else if grant, ok := g.grantFor(u, n.ID, company, grants); ok {
			out[n.ID] = node.Listed{Shared: &node.Shared{Owner: g.companyName(company), ExpiresAt: grant.ExpiresAt}}
		}
	}
	for ref, number := range g.numbers(own...) {
		id, _ := ref.Node()
		out[id] = node.Listed{Number: number}
	}
	return out
}

func (g *Guard) companyName(id string) string {
	c, _ := g.Companies.Get(id)
	return c.Name
}

// computerName is what the panel calls a computer.
func (g *Guard) computerName(id string) string {
	n, ok := g.Nodes.Get(id)
	if !ok {
		return id
	}
	return cmp.Or(n.Name, n.Hostname, id)
}

// partyJSON is an account or a computer as the other side sees it.
type partyJSON struct {
	Kind string `json:"kind"` // account or computer
	Name string `json:"name"`
	// Email and Unverified are an account's.
	Email      string `json:"email,omitempty"`
	Unverified bool   `json:"unverified,omitempty"`
	// Owner is the company a computer belongs to.
	Owner string `json:"owner,omitempty"`
}

type computerJSON struct {
	ID   string `json:"id"`
	Name string `json:"name"`
}

type requestJSON struct {
	ID        string    `json:"id"`
	From      partyJSON `json:"from"`
	To        partyJSON `json:"to"`
	Computer  string    `json:"computer,omitempty"` // the ID of the one asked for
	CreatedAt time.Time `json:"created_at"`
}

// sentJSON shows the asker no more than they knew.
type sentJSON struct {
	ID        string    `json:"id"`
	Number    string    `json:"number"`
	Refused   bool      `json:"refused"`
	CreatedAt time.Time `json:"created_at"`
}

type grantJSON struct {
	ID        string         `json:"id"`
	To        partyJSON      `json:"to"`
	Owner     string         `json:"owner"`
	All       bool           `json:"all"`
	Computers []computerJSON `json:"computers"`
	ExpiresAt *time.Time     `json:"expires_at,omitempty"`
	CreatedAt time.Time      `json:"created_at"`
	// MayEnd: the caller may delete it.
	MayEnd bool `json:"may_end"`
}

func (g *Guard) party(ref sharing.Ref) partyJSON {
	if id, ok := ref.User(); ok {
		u, ok := g.Users.Get(id)
		if !ok {
			return partyJSON{Kind: "account"}
		}
		return partyJSON{Kind: "account", Name: u.Name, Email: u.Email, Unverified: u.Unverified}
	}
	id, _ := ref.Node()
	company, _ := g.Nodes.Company(id)
	return partyJSON{Kind: "computer", Name: g.computerName(id), Owner: g.companyName(company)}
}

func (g *Guard) viewGrant(u *auth.User, grant sharing.Grant) grantJSON {
	to := g.party(grant.To)
	if company, _ := g.companyOf(grant.To); company != u.Company && !u.Manages(company) {
		to.Email = maskEmail(to.Email) // a number is all it took to give this
	}
	v := grantJSON{
		ID: grant.ID, To: to, Owner: g.companyName(grant.Company), All: grant.Computer == "",
		Computers: []computerJSON{}, ExpiresAt: grant.ExpiresAt, CreatedAt: grant.CreatedAt, MayEnd: g.mayEnd(u, grant),
	}
	for _, id := range g.nodesOf(grant) {
		v.Computers = append(v.Computers, computerJSON{id, g.computerName(id)})
	}
	return v
}

// mayEnd: who gave a permission takes it back, who got it may leave.
func (g *Guard) mayEnd(u *auth.User, grant sharing.Grant) bool {
	if id, ok := grant.To.User(); ok && u.ID == id {
		return true
	}
	to, ok := g.companyOf(grant.To)
	return g.decides(u, grant.Company) || ok && g.decides(u, to)
}

// maskEmail shows enough of an email for somebody who knows it.
func maskEmail(email string) string {
	name, domain, ok := strings.Cut(email, "@")
	if !ok {
		return ""
	}
	r := []rune(name)
	if len(r) > 2 {
		r = r[:2]
	} else if len(r) > 0 {
		r = r[:1]
	}
	return string(r) + "***@" + domain
}

var (
	errUnknownID   = errors.New("no account or computer has this ID")
	errOwnID       = errors.New("this ID is your own")
	errCannotGrant = errors.New("this account cannot give permission")
	errNoComputers = errors.New("choose the computers")
	errBadComputer = errors.New("not a computer you manage")
	errBadHours    = errors.New("hours is how long it lasts, 0 until it is taken back")
	errTries       = errors.New("too many tries, wait an hour")
)

// RegisterSharingRoutes mounts the permissions on users, a group that only lets
// panel users in:
//
//	GET    /sharing                       the caller's number, requests and permissions
//	POST   /sharing/lookup                {number}: whose it is
//	POST   /sharing/requests              {number}: ask for permission
//	DELETE /sharing/requests/:id          take that back
//	POST   /sharing/requests/:id/accept   {all | computers, hours}
//	POST   /sharing/requests/:id/refuse
//	POST   /sharing/grants                {number, all | computers, hours}
//	DELETE /sharing/grants/:id            take back, or leave
//
// Everybody may ask. Only who manages computers gives.
func (g *Guard) RegisterSharingRoutes(users gin.IRouter) {
	tries := limit.New(numberTries, time.Hour)

	fail := func(c *gin.Context, err error) {
		for _, known := range []struct {
			err    error
			status int
			code   string
		}{
			{sharing.ErrNoStorage, http.StatusConflict, "storage_required"},
			{sharing.ErrNotFound, http.StatusNotFound, "not_found"},
			{sharing.ErrRefused, http.StatusConflict, "refused"},
			{sharing.ErrTooMany, http.StatusConflict, "too_many"},
			{errUnknownID, http.StatusNotFound, "unknown_id"},
			{errOwnID, http.StatusConflict, "own_id"},
			{errCannotGrant, http.StatusConflict, "cannot_grant"},
			{errNoComputers, http.StatusBadRequest, "no_computers"},
			{errBadComputer, http.StatusBadRequest, "bad_computer"},
			{errBadHours, http.StatusBadRequest, "bad_hours"},
			{errTries, http.StatusTooManyRequests, "too_many_tries"},
		} {
			if errors.Is(err, known.err) {
				refuse(c, known.status, known.code, known.err.Error())
				return
			}
		}
		g.Log.Errorw("Permission change failed", "error", err)
		refuse(c, http.StatusInternalServerError, "storage", "database error")
	}
	caller := func(c *gin.Context) (*auth.User, bool) {
		u, ok := g.User(c)
		if !ok {
			refuse(c, http.StatusUnauthorized, "unknown_user", "user no longer exists")
		}
		return u, ok
	}
	// find looks a number up, for somebody who has not tried too many.
	find := func(u *auth.User, number string) (sharing.Ref, string, error) {
		if !g.Sharing.Available() {
			return "", "", sharing.ErrNoStorage
		}
		if !tries.Take(u.ID) {
			return "", "", errTries
		}
		ref, ok := g.Sharing.Find(number)
		if !ok {
			return "", "", errUnknownID
		}
		company, ok := g.companyOf(ref)
		if !ok {
			return "", "", errUnknownID
		}
		return ref, company, nil
	}
	type numberJSON struct {
		Number string `json:"number"`
	}
	type givenJSON struct {
		All       bool     `json:"all"`
		Computers []string `json:"computers"`
		// Hours has no default: nobody gives a permission without an end by
		// leaving something out.
		Hours *int `json:"hours"`
	}
	bind := func(c *gin.Context, to any) bool {
		if err := c.ShouldBindJSON(to); err != nil {
			refuse(c, http.StatusBadRequest, "bad_request", "invalid request body")
			return false
		}
		return true
	}
	// grants turns what u chose into permissions for to. company is the one all
	// refers to.
	grants := func(u *auth.User, to sharing.Ref, company string, given givenJSON) ([]sharing.Grant, error) {
		if given.Hours == nil || *given.Hours < 0 || *given.Hours > maxHours {
			return nil, errBadHours
		}
		one := sharing.Grant{To: to, CreatedBy: u.ID}
		if *given.Hours > 0 {
			end := time.Now().UTC().Add(time.Duration(*given.Hours) * time.Hour)
			one.ExpiresAt = &end
		}
		if given.All {
			one.Company = company
			return []sharing.Grant{one}, nil
		}
		if len(given.Computers) == 0 {
			return nil, errNoComputers
		}
		list := []sharing.Grant{}
		for _, id := range given.Computers {
			of, ok := g.Nodes.Company(id)
			if !ok || !g.decides(u, of) {
				return nil, errBadComputer
			}
			one.Company, one.Computer = of, id
			list = append(list, one)
		}
		return list, nil
	}
	// give saves permissions and tells everybody they are about.
	give := func(c *gin.Context, u *auth.User, request string, list []sharing.Grant) {
		// Not while a company is deleted or a computer moved.
		g.Companies.Edit.Lock()
		list, err := g.Sharing.Give(request, list)
		g.Companies.Edit.Unlock()
		if err != nil {
			fail(c, err)
			return
		}
		out := []grantJSON{}
		for _, grant := range list {
			out = append(out, g.viewGrant(u, grant))
			g.Log.Infow("Permission given", "to", grant.To, "company", grant.Company, "computer", grant.Computer, "until", grant.ExpiresAt, "by", u.ID)
		}
		g.tell(g.nodesOf(list...), g.peopleOf(list))
		c.JSON(http.StatusCreated, gin.H{"grants": out})
	}

	r := users.Group("/sharing")

	r.GET("", func(c *gin.Context) {
		u, ok := caller(c)
		if !ok {
			return
		}
		me := sharing.User(u.ID)
		incoming, sent, given, received := []requestJSON{}, []sentJSON{}, []grantJSON{}, []grantJSON{}
		for _, req := range g.Sharing.Requests() {
			if req.From == u.ID {
				sent = append(sent, sentJSON{req.ID, g.numbers(req.To)[req.To], req.RefusedAt != nil, req.CreatedAt})
			}
			if company, ok := g.companyOf(req.To); ok && req.RefusedAt == nil && g.decides(u, company) {
				computer, _ := req.To.Node()
				incoming = append(incoming, requestJSON{req.ID, g.party(sharing.User(req.From)), g.party(req.To), computer, req.CreatedAt})
			}
		}
		for _, grant := range g.Sharing.Grants() {
			if g.decides(u, grant.Company) {
				given = append(given, g.viewGrant(u, grant))
			} else if g.isFor(u, grant.To) {
				received = append(received, g.viewGrant(u, grant))
			}
		}
		c.JSON(http.StatusOK, gin.H{
			"available": g.Sharing.Available(), "number": g.numbers(me)[me], "can_give": g.decides(u, u.Company),
			"incoming": incoming, "sent": sent, "given": given, "received": received,
		})
	})

	r.POST("/lookup", func(c *gin.Context) {
		u, ok := caller(c)
		var req numberJSON
		if !ok || !bind(c, &req) {
			return
		}
		ref, company, err := find(u, req.Number)
		if err == nil && company == u.Company {
			err = errOwnID
		}
		if err != nil {
			fail(c, err)
			return
		}
		p := g.party(ref)
		if p.Email != "" {
			p.Email = maskEmail(p.Email)
		}
		c.JSON(http.StatusOK, gin.H{"party": p})
	})

	r.POST("/requests", func(c *gin.Context) {
		u, ok := caller(c)
		var req numberJSON
		if !ok || !bind(c, &req) {
			return
		}
		ref, company, err := find(u, req.Number)
		if err != nil {
			fail(c, err)
			return
		}
		if id, ok := ref.Node(); ok {
			if g.MayConnect(u.ID, id) {
				c.JSON(http.StatusOK, gin.H{"allowed": true, "computers": []string{id}})
				return
			}
		} else {
			id, _ := ref.User()
			other, _ := g.Users.Get(id)
			switch {
			case company == u.Company:
				fail(c, errOwnID)
				return
			case other == nil || !g.decides(other, company):
				fail(c, errCannotGrant)
				return
			case slices.ContainsFunc(g.Sharing.Grants(), func(grant sharing.Grant) bool {
				return grant.Company == company && grant.Computer == "" && g.isFor(u, grant.To)
			}):
				c.JSON(http.StatusOK, gin.H{"allowed": true, "computers": g.Nodes.InCompany(company)})
				return
			}
		}
		asked, added, err := g.Sharing.Ask(u.ID, ref)
		if err != nil {
			fail(c, err)
			return
		}
		if added {
			g.Log.Infow("Permission asked for", "to", ref, "by", u.ID)
			g.tell(nil, append(g.peopleOf(nil, company), u.ID))
		}
		c.JSON(http.StatusAccepted, gin.H{"allowed": false, "id": asked.ID})
	})

	// waiting is the request in the path, if the caller answers it.
	waiting := func(c *gin.Context) (*auth.User, sharing.Request, string, bool) {
		u, ok := caller(c)
		if !ok {
			return nil, sharing.Request{}, "", false
		}
		req, ok := g.Sharing.Request(c.Param("id"))
		company, known := g.companyOf(req.To)
		if !ok || !known || !g.decides(u, company) {
			fail(c, sharing.ErrNotFound)
			return nil, sharing.Request{}, "", false
		}
		return u, req, company, true
	}

	r.POST("/requests/:id/accept", func(c *gin.Context) {
		u, req, company, ok := waiting(c)
		var given givenJSON
		if !ok || !bind(c, &given) {
			return
		}
		list, err := grants(u, sharing.User(req.From), company, given)
		if err != nil {
			fail(c, err)
			return
		}
		give(c, u, req.ID, list)
	})

	r.POST("/requests/:id/refuse", func(c *gin.Context) {
		u, req, company, ok := waiting(c)
		if !ok {
			return
		}
		if err := g.Sharing.Refuse(req.ID); err != nil {
			fail(c, err)
			return
		}
		g.Log.Infow("Permission refused", "to", req.From, "by", u.ID)
		g.tell(nil, append(g.peopleOf(nil, company), req.From))
		c.JSON(http.StatusOK, gin.H{"ok": true})
	})

	r.DELETE("/requests/:id", func(c *gin.Context) {
		u, ok := caller(c)
		if !ok {
			return
		}
		for _, req := range g.Sharing.Requests() {
			if req.ID != c.Param("id") || req.From != u.ID {
				continue
			}
			// A refused one stays, or its asker could ask again at once.
			if req.RefusedAt != nil {
				fail(c, sharing.ErrRefused)
				return
			}
			if err := g.Sharing.Withdraw(req.ID); err != nil {
				fail(c, err)
				return
			}
			company, _ := g.companyOf(req.To)
			g.tell(nil, append(g.peopleOf(nil, company), u.ID))
			c.JSON(http.StatusOK, gin.H{"ok": true})
			return
		}
		fail(c, sharing.ErrNotFound)
	})

	r.POST("/grants", func(c *gin.Context) {
		u, ok := caller(c)
		var req struct {
			numberJSON
			givenJSON
		}
		if !ok || !bind(c, &req) {
			return
		}
		if !g.decides(u, u.Company) {
			refuse(c, http.StatusForbidden, "not_admin", "only an admin may do this")
			return
		}
		list, err := grants(u, "", u.Company, req.givenJSON)
		if err != nil {
			fail(c, err)
			return
		}
		ref, company, err := find(u, req.Number)
		if err == nil && company == u.Company {
			err = errOwnID
		}
		if err != nil {
			fail(c, err)
			return
		}
		for i := range list {
			list[i].To = ref
		}
		give(c, u, "", list)
	})

	r.DELETE("/grants/:id", func(c *gin.Context) {
		u, ok := caller(c)
		if !ok {
			return
		}
		for _, grant := range g.Sharing.Grants() {
			if grant.ID != c.Param("id") || !g.mayEnd(u, grant) {
				continue
			}
			people := g.peopleOf([]sharing.Grant{grant})
			if err := g.Sharing.Revoke(grant.ID); err != nil {
				fail(c, err)
				return
			}
			g.Log.Infow("Permission ended", "of", grant.To, "company", grant.Company, "computer", grant.Computer, "by", u.ID)
			g.tell(g.nodesOf(grant), people)
			c.JSON(http.StatusOK, gin.H{"ok": true})
			return
		}
		fail(c, sharing.ErrNotFound)
	})
}
