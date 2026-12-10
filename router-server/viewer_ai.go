package main

import (
	"encoding/json"
	"fmt"
	"log"
	"net/http"
	"net/url"
	"regexp"
	"strconv"
	"strings"
)

// PW_VIEWER_AI_ORIGINS lets the operator allow the browser viewer's AI copilot to call one or more
// OpenAI-compatible endpoints directly from the page. The default is empty: no AI in the browser and a
// connect-src of 'self' only. Each valid origin is appended to connect-src and nothing else in the CSP
// changes. The page learns the list from GET /viewer/config.json and never calls an origin outside it.

// viewerAIOrigins is the validated, normalized list. Set once at startup; tests may swap it.
var viewerAIOrigins []string

var viewerHostPattern = regexp.MustCompile(`^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)*$`)

const viewerForbiddenOriginChars = "\"'`;,*\\<>|^{}"

// normalizeViewerAIOrigin accepts exactly scheme://host[:port]: https, or http only for localhost,
// 127.0.0.1 and [::1]. Wildcards, paths, queries, userinfo, quotes, semicolons and whitespace are errors.
// The result is lower-case with the scheme's default port dropped, which is how a browser prints it.
func normalizeViewerAIOrigin(raw string) (string, error) {
	if raw == "" {
		return "", fmt.Errorf("empty origin")
	}
	for _, r := range raw {
		if r <= ' ' || r >= 0x7f || strings.ContainsRune(viewerForbiddenOriginChars, r) {
			return "", fmt.Errorf("contains a character that is not allowed in an origin")
		}
	}
	u, err := url.Parse(raw)
	if err != nil {
		return "", fmt.Errorf("not a valid origin")
	}
	scheme := strings.ToLower(u.Scheme)
	if scheme != "https" && scheme != "http" {
		return "", fmt.Errorf("scheme must be https (or http for a loopback host)")
	}
	if u.Opaque != "" || u.User != nil || u.Path != "" || u.RawPath != "" || u.RawQuery != "" || u.ForceQuery ||
		u.Fragment != "" || strings.HasSuffix(raw, "/") || strings.Contains(raw, "#") || strings.Contains(raw, "?") {
		return "", fmt.Errorf("must be scheme://host[:port] with no path, query or credentials")
	}
	host := strings.ToLower(u.Hostname())
	if host == "" {
		return "", fmt.Errorf("no host")
	}
	loopback := host == "localhost" || host == "127.0.0.1" || host == "::1"
	display := host
	if host == "::1" {
		display = "[::1]"
	} else if !viewerHostPattern.MatchString(host) {
		return "", fmt.Errorf("invalid host")
	}
	if scheme == "http" && !loopback {
		return "", fmt.Errorf("plain http is only allowed for localhost, 127.0.0.1 and [::1]")
	}
	out := scheme + "://" + display
	if strings.HasSuffix(raw, ":") {
		return "", fmt.Errorf("invalid port")
	}
	if p := u.Port(); p != "" {
		n, err := strconv.Atoi(p)
		if err != nil || n < 1 || n > 65535 || strconv.Itoa(n) != p {
			return "", fmt.Errorf("invalid port")
		}
		if !(scheme == "https" && n == 443) && !(scheme == "http" && n == 80) {
			out += ":" + p
		}
	}
	return out, nil
}

// parseViewerAIOrigins splits a comma-separated list. Invalid entries are dropped (fail closed: the
// AI feature only ever gets narrower) and reported so the caller can log them; duplicates collapse.
func parseViewerAIOrigins(raw string) (valid []string, rejected map[string]string) {
	rejected = map[string]string{}
	seen := map[string]bool{}
	for _, entry := range strings.Split(raw, ",") {
		entry = strings.TrimSpace(entry)
		if entry == "" {
			continue
		}
		n, err := normalizeViewerAIOrigin(entry)
		if err != nil {
			rejected[entry] = err.Error()
			continue
		}
		if !seen[n] {
			seen[n] = true
			valid = append(valid, n)
		}
	}
	return valid, rejected
}

func initViewerAIConfig() {
	valid, rejected := parseViewerAIOrigins(getEnv("PW_VIEWER_AI_ORIGINS", ""))
	for entry, why := range rejected {
		if len(entry) > 80 {
			entry = entry[:80] + "..."
		}
		log.Printf("PW_VIEWER_AI_ORIGINS: ignoring %q: %s", entry, why)
	}
	viewerAIOrigins = valid
}

// viewerCSPFor returns the viewer CSP with each AI origin appended to connect-src, and nothing else changed.
func viewerCSPFor(origins []string) string {
	if len(origins) == 0 {
		return viewerCSP
	}
	return strings.Replace(viewerCSP, "connect-src 'self'", "connect-src 'self' "+strings.Join(origins, " "), 1)
}

// handleViewerConfig serves {"aiOrigins":[...]} so the page can learn the allowed AI origins without inline script.
func handleViewerConfig(w http.ResponseWriter, r *http.Request) {
	origins := viewerAIOrigins
	if origins == nil {
		origins = []string{}
	}
	body, _ := json.Marshal(struct {
		AIOrigins []string `json:"aiOrigins"`
	}{origins})
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	if r.Method == http.MethodHead {
		return
	}
	_, _ = w.Write(body)
}
