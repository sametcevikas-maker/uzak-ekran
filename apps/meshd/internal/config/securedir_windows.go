package config

import (
	"fmt"

	"golang.org/x/sys/windows"
)

// secureDir gives dir a protected DACL: full control for SYSTEM and
// Administrators; nothing for anyone else. Inheritable entries reach the
// files already in it. An elevated meshd (the agent runs it as SYSTEM or as
// an elevated administrator) also makes Administrators the owner, so that a
// non-elevated process of the same user cannot open the private keys; a
// non-elevated meshd (userspace mode) adds its own user instead.
func secureDir(dir string) error {
	token := windows.GetCurrentProcessToken()
	elevated := token.IsElevated()
	sddl := "O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)"
	if !elevated {
		tu, err := token.GetTokenUser()
		if err != nil {
			return fmt.Errorf("state_dir: current user: %w", err)
		}
		sddl = "D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;" + tu.User.Sid.String() + ")"
	}
	sd, err := windows.SecurityDescriptorFromString(sddl)
	if err != nil {
		return fmt.Errorf("state_dir: %w", err)
	}
	dacl, _, err := sd.DACL()
	if err != nil {
		return fmt.Errorf("state_dir: %w", err)
	}
	info := windows.SECURITY_INFORMATION(windows.DACL_SECURITY_INFORMATION | windows.PROTECTED_DACL_SECURITY_INFORMATION)
	if elevated {
		owner, _, err := sd.Owner()
		if err != nil {
			return fmt.Errorf("state_dir: %w", err)
		}
		err = windows.SetNamedSecurityInfo(dir, windows.SE_FILE_OBJECT, info|windows.OWNER_SECURITY_INFORMATION, owner, nil, dacl, nil)
		if err == nil {
			return nil
		}
		// The token may not allow Administrators as owner; the DACL alone still
		// shuts other users out.
	}
	err = windows.SetNamedSecurityInfo(dir, windows.SE_FILE_OBJECT, info, nil, nil, dacl, nil)
	if err != nil {
		return fmt.Errorf("state_dir %s: setting permissions: %w", dir, err)
	}
	return nil
}
