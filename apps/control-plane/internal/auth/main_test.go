package auth

import (
	"os"
	"testing"

	"golang.org/x/crypto/bcrypt"
)

// The tests sign in some hundred times, which is slow on purpose otherwise.
func TestMain(m *testing.M) {
	passwordCost = bcrypt.MinCost
	dummyHash, _ = bcrypt.GenerateFromPassword([]byte("uzek-dummy-password"), passwordCost)
	os.Exit(m.Run())
}
