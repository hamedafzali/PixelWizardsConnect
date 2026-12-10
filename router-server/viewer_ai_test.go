package main

import (
	"encoding/json"
	"net/http"
	"reflect"
	"strings"
	"testing"
)

func withViewerAIOrigins(t *testing.T, origins []string) {
	t.Helper()
	prev := viewerAIOrigins
	viewerAIOrigins = origins
	t.Cleanup(func() { viewerAIOrigins = prev })
}

func TestViewerAIOrigins_Parse(t *testing.T) {
	valid := map[string]string{
		"https://api.example.org":        "https://api.example.org",
		"HTTPS://API.Example.org":        "https://api.example.org",
		"https://api.example.org:8443":   "https://api.example.org:8443",
		"https://api.example.org:443":    "https://api.example.org",
		"http://localhost:11434":         "http://localhost:11434",
		"http://127.0.0.1:11434":         "http://127.0.0.1:11434",
		"http://[::1]:11434":             "http://[::1]:11434",
		"https://203.0.113.7:9443":       "https://203.0.113.7:9443",
		"http://localhost:80":            "http://localhost",
		"https://llm-1.internal.example": "https://llm-1.internal.example",
	}
	for in, want := range valid {
		got, err := normalizeViewerAIOrigin(in)
		if err != nil || got != want {
			t.Errorf("%q: got %q, %v; want %q", in, got, err, want)
		}
	}
	invalid := []string{
		"", "api.example.org", "ftp://api.example.org", "ws://api.example.org", "http://api.example.org",
		"http://203.0.113.7:11434", "https://*.example.org", "https://*", "*", "https://api.example.org/",
		"https://api.example.org/v1", "https://api.example.org?x=1", "https://api.example.org#f",
		"https://user:pw@api.example.org", "https://api.example.org;", "https://api.example.org'", "https://api.example.org\"",
		"https://api .example.org", "https://api.example.org\t", "https://api.example.org:0", "https://api.example.org:70000",
		"https://api.example.org:abc", "https://api.example.org:", "https://", "https://-bad.example.org",
		"https://api.example.org\n", "https://exämple.org", "http://localhost.example.org", "https://api.example.org:0443",
		"https://a_b.example.org", "https://[::2]", "https://api.example.org%2f",
	}
	for _, in := range invalid {
		if got, err := normalizeViewerAIOrigin(in); err == nil {
			t.Errorf("%q: accepted as %q, want an error", in, got)
		}
	}
}

func TestViewerAIOrigins_ParseListDropsInvalidAndDeduplicates(t *testing.T) {
	valid, rejected := parseViewerAIOrigins(" https://a.example.org , http://localhost:11434,https://*.example.org,https://A.example.org,,http://203.0.113.9 ")
	if want := []string{"https://a.example.org", "http://localhost:11434"}; !reflect.DeepEqual(valid, want) {
		t.Errorf("valid = %v, want %v", valid, want)
	}
	if len(rejected) != 2 {
		t.Errorf("rejected = %v, want 2 entries", rejected)
	}
	if v, r := parseViewerAIOrigins(""); len(v) != 0 || len(r) != 0 {
		t.Errorf("empty input: %v %v", v, r)
	}
}

func TestViewerCSP_UnchangedWithoutAIOrigins(t *testing.T) {
	if got := viewerCSPFor(nil); got != wantViewerCSP {
		t.Errorf("CSP = %q", got)
	}
	withViewerAIOrigins(t, nil)
	rec := viewerGet(newMux(), http.MethodGet, "/viewer/")
	assertViewerHeaders(t, rec, "default")
}

func TestViewerCSP_WithAIOriginsOnlyConnectSrcChanges(t *testing.T) {
	origins := []string{"https://api.example.org", "http://localhost:11434"}
	withViewerAIOrigins(t, origins)
	want := strings.Replace(wantViewerCSP, "connect-src 'self'", "connect-src 'self' https://api.example.org http://localhost:11434", 1)
	for _, target := range []string{"/viewer/", "/viewer/app.js", "/viewer/config.json", "/viewer/nope.js"} {
		rec := viewerGet(newMux(), http.MethodGet, target)
		if got := rec.Header().Get("Content-Security-Policy"); got != want {
			t.Errorf("%s: CSP = %q, want %q", target, got, want)
		}
	}
	if strings.Contains(want, "*") || strings.Count(want, "connect-src") != 1 {
		t.Errorf("unexpected CSP %q", want)
	}
}

func TestViewerConfigJSON(t *testing.T) {
	mux := newMux()
	// default: an empty list, never null
	withViewerAIOrigins(t, nil)
	rec := viewerGet(mux, http.MethodGet, "/viewer/config.json")
	if rec.Code != http.StatusOK {
		t.Fatalf("status %d", rec.Code)
	}
	if ct := rec.Header().Get("Content-Type"); ct != "application/json; charset=utf-8" {
		t.Errorf("Content-Type = %q", ct)
	}
	assertViewerHeaders(t, rec, "config.json")
	if got := strings.TrimSpace(rec.Body.String()); got != `{"aiOrigins":[]}` {
		t.Errorf("body = %q", got)
	}

	withViewerAIOrigins(t, []string{"https://api.example.org"})
	rec = viewerGet(mux, http.MethodGet, "/viewer/config.json")
	var cfg struct {
		AIOrigins []string `json:"aiOrigins"`
	}
	if err := json.Unmarshal(rec.Body.Bytes(), &cfg); err != nil || !reflect.DeepEqual(cfg.AIOrigins, []string{"https://api.example.org"}) {
		t.Errorf("body = %q (%v)", rec.Body.String(), err)
	}
	for _, h := range []string{"X-Content-Type-Options", "Referrer-Policy", "Cache-Control"} {
		if rec.Header().Get(h) == "" {
			t.Errorf("missing %s", h)
		}
	}
}

func TestViewerConfigJSON_MethodsAndHead(t *testing.T) {
	mux := newMux()
	if rec := viewerGet(mux, http.MethodPost, "/viewer/config.json"); rec.Code != http.StatusMethodNotAllowed {
		t.Errorf("POST status %d, want 405", rec.Code)
	}
	if rec := viewerGet(mux, http.MethodHead, "/viewer/config.json"); rec.Code != http.StatusOK || rec.Body.Len() != 0 {
		// HEAD must not return a body
		t.Errorf("HEAD status %d, body %d", rec.Code, rec.Body.Len())
	}
}
