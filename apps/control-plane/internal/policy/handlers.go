package policy

import (
	"errors"
	"net/http"

	"github.com/gin-gonic/gin"
	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/config"
)

func GetPolicyHandler(engine *Engine) gin.HandlerFunc {
	return func(c *gin.Context) {
		p := engine.GetPolicy()

		rules := make([]gin.H, len(p.Rules))
		for i, r := range p.Rules {
			rules[i] = gin.H{
				"action":   r.Action,
				"src":      r.Src,
				"dst":      r.Dst,
				"ports":    r.Ports,
				"protocol": r.Protocol,
			}
		}

		c.JSON(http.StatusOK, gin.H{
			"rules":          rules,
			"tag_owners":     p.TagOwners,
			"subnet_routers": p.SubnetRouters,
			"exit_nodes":     p.ExitNodes,
		})
	}
}

func UpdatePolicyHandler(engine *Engine, authMgr *auth.Manager) gin.HandlerFunc {
	return func(c *gin.Context) {
		var req struct {
			Rules         []config.ACLRule  `json:"rules"`
			TagOwners     map[string]string `json:"tag_owners"`
			SubnetRouters []string          `json:"subnet_routers"`
			ExitNodes     []string          `json:"exit_nodes"`
		}

		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": err.Error()})
			return
		}

		rules := make([]config.ACLRule, len(req.Rules))
		copy(rules, req.Rules)

		policy := &Policy{
			Rules:         rules,
			TagOwners:     req.TagOwners,
			SubnetRouters: req.SubnetRouters,
			ExitNodes:     req.ExitNodes,
		}

		if err := engine.UpdatePolicy(policy); err != nil {
			status := http.StatusInternalServerError
			if errors.Is(err, ErrInvalidPolicy) {
				status = http.StatusBadRequest
			}
			c.JSON(status, gin.H{"error": err.Error()})
			return
		}

		c.JSON(http.StatusOK, gin.H{"status": "updated"})
	}
}
