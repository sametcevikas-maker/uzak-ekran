package derp

import (
	"net/http"

	"github.com/gin-gonic/gin"
)

func GetMapHandler(mapManager *MapManager) gin.HandlerFunc {
	return func(c *gin.Context) {
		m := mapManager.GetMap()

		regions := make([]gin.H, len(m.Regions))
		for i, r := range m.Regions {
			nodes := make([]gin.H, len(r.Nodes))
			for j, n := range r.Nodes {
				nodes[j] = gin.H{
					"name":      n.Name,
					"hostname":  n.HostName,
					"ipv4":      n.IPv4,
					"ipv6":      n.IPv6,
					"insecure":  n.Insecure,
				}
			}
			regions[i] = gin.H{
				"region_id":   r.RegionID,
				"region_code": r.RegionCode,
				"region_name": r.RegionName,
				"nodes":       nodes,
			}
		}

		c.JSON(http.StatusOK, gin.H{
			"regions":        regions,
			"default_region": m.DefaultRegion,
			"stun_servers":   m.STUNServers,
		})
	}
}