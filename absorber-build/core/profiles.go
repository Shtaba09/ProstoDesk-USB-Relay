package main

import (
	"embed"
	"encoding/json"
	"fmt"
	"os"
	"sort"
	"strconv"
	"strings"
)

//go:embed profiles.json
var profileFS embed.FS

type WasteDef struct {
	Addresses []int   `json:"addresses"`
	Divider   float64 `json:"divider"`
}

type Profile struct {
	Name          string              `json:"name"`
	Aliases       []string            `json:"aliases"`
	Vendor        string              `json:"vendor"`
	ReadKey       []int               `json:"read_key"`
	WriteKey      string              `json:"write_key"`
	Waste         map[string]WasteDef `json:"waste"`
	Reset         map[string]int      `json:"reset"`
	CommitAndMask map[string]int      `json:"commit_and_mask"`
	Notes         string              `json:"notes"`
}

type profileFile struct {
	Profiles []Profile `json:"profiles"`
}

func loadProfiles(path string) ([]Profile, error) {
	var b []byte
	var err error
	if path != "" {
		b, err = os.ReadFile(path)
	} else {
		b, err = profileFS.ReadFile("profiles.json")
	}
	if err != nil {
		return nil, err
	}
	var f profileFile
	if err := json.Unmarshal(b, &f); err != nil {
		return nil, err
	}
	for i := range f.Profiles {
		if len(f.Profiles[i].ReadKey) != 2 {
			return nil, fmt.Errorf("profile %s: read_key must contain 2 bytes", f.Profiles[i].Name)
		}
	}
	return f.Profiles, nil
}

func matchProfile(profiles []Profile, model string) *Profile {
	u := strings.ToUpper(strings.TrimSpace(model))
	u = strings.TrimSuffix(u, " SERIES")
	for i := range profiles {
		p := &profiles[i]
		names := append([]string{p.Name}, p.Aliases...)
		for _, n := range names {
			nu := strings.ToUpper(n)
			if u == nu || strings.Contains(u, nu) {
				return p
			}
		}
	}
	return nil
}

func profileRKey(p *Profile) uint16 { return uint16(p.ReadKey[0]) | uint16(p.ReadKey[1])<<8 }

func sortedReset(p *Profile) [][2]int {
	out := make([][2]int, 0, len(p.Reset))
	for k, v := range p.Reset {
		n, err := strconv.Atoi(k)
		if err == nil {
			out = append(out, [2]int{n, v})
		}
	}
	sort.Slice(out, func(i, j int) bool { return out[i][0] < out[j][0] })
	return out
}
