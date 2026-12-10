package main

import (
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
)

const wantViewerCSP = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' blob: data:; " +
	"media-src 'self' blob:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'"

func assertViewerHeaders(t *testing.T, rec *httptest.ResponseRecorder, label string) {
	t.Helper()
	h := rec.Header()
	if got := h.Get("Content-Security-Policy"); got != wantViewerCSP {
		t.Errorf("%s: CSP = %q, want %q", label, got, wantViewerCSP)
	}
	if got := h.Get("X-Content-Type-Options"); got != "nosniff" {
		t.Errorf("%s: X-Content-Type-Options = %q", label, got)
	}
	if got := h.Get("Referrer-Policy"); got != "no-referrer" {
		t.Errorf("%s: Referrer-Policy = %q", label, got)
	}
}

func viewerGet(mux http.Handler, method, target string) *httptest.ResponseRecorder {
	req := httptest.NewRequest(method, target, nil)
	rec := httptest.NewRecorder()
	mux.ServeHTTP(rec, req)
	return rec
}

func TestViewer_IndexHasExactHeaders(t *testing.T) {
	mux := newMux()
	for _, target := range []string{"/viewer/", "/viewer/index.html"} {
		rec := viewerGet(mux, http.MethodGet, target)
		if rec.Code != http.StatusOK {
			t.Fatalf("%s: status %d", target, rec.Code)
		}
		if ct := rec.Header().Get("Content-Type"); ct != "text/html; charset=utf-8" {
			t.Errorf("%s: Content-Type = %q", target, ct)
		}
		assertViewerHeaders(t, rec, target)
		body := rec.Body.String()
		if !strings.Contains(body, "<html") {
			t.Errorf("%s: body is not the index page", target)
		}
		// A strict CSP forbids inline script and style; the page must not rely on either.
		if strings.Contains(body, "<style") || strings.Contains(body, " style=") || strings.Contains(strings.ToLower(body), "onclick=") {
			t.Errorf("%s: index uses inline style or handlers, which the CSP blocks", target)
		}
		for _, line := range strings.Split(body, "<script")[1:] {
			if !strings.Contains(strings.SplitN(line, ">", 2)[0], "src=") {
				t.Errorf("%s: inline <script> found", target)
			}
		}
	}
}

func TestViewer_RedirectsWithoutTrailingSlash(t *testing.T) {
	rec := viewerGet(newMux(), http.MethodGet, "/viewer")
	if rec.Code != http.StatusMovedPermanently {
		t.Fatalf("status %d, want 301", rec.Code)
	}
	if loc := rec.Header().Get("Location"); loc != "/viewer/" {
		t.Fatalf("Location = %q", loc)
	}
}

func TestViewer_ContentTypesAndHeadersPerFile(t *testing.T) {
	mux := newMux()
	cases := map[string]string{
		"/viewer/viewer.css": "text/css; charset=utf-8",
		"/viewer/app.js":     "text/javascript; charset=utf-8",
	}
	for target, want := range cases {
		rec := viewerGet(mux, http.MethodGet, target)
		if rec.Code != http.StatusOK {
			t.Fatalf("%s: status %d", target, rec.Code)
		}
		if got := rec.Header().Get("Content-Type"); got != want {
			t.Errorf("%s: Content-Type = %q, want %q", target, got, want)
		}
		assertViewerHeaders(t, rec, target)
	}
}

func TestViewer_HeadIsAllowedOthersAreNot(t *testing.T) {
	mux := newMux()
	if rec := viewerGet(mux, http.MethodHead, "/viewer/"); rec.Code != http.StatusOK || rec.Body.Len() != 0 {
		t.Fatalf("HEAD: status %d, body %d bytes", rec.Code, rec.Body.Len())
	}
	rec := viewerGet(mux, http.MethodPost, "/viewer/")
	if rec.Code != http.StatusMethodNotAllowed {
		t.Fatalf("POST: status %d, want 405", rec.Code)
	}
}

func TestViewer_UnknownAndUnsafePathsAre404(t *testing.T) {
	mux := newMux()
	for _, target := range []string{
		"/viewer/nope.js",
		"/viewer/tests/framing.test.mjs", // tests are not embedded
		"/viewer/tests/",
		"/viewer/../main.go",
		"/viewer/%2e%2e/main.go",
		"/viewer/..%2fmain.go",
		"/viewer/index.html/",
		"/viewer/viewer.go",
		"/viewer/%5c..%5cmain.go",
	} {
		rec := viewerGet(mux, http.MethodGet, target)
		if rec.Code == http.StatusOK {
			t.Errorf("%s: served (200), want a 404 or redirect", target)
		}
	}
	rec := viewerGet(mux, http.MethodGet, "/viewer/nope.js")
	if rec.Code != http.StatusNotFound {
		t.Errorf("unknown file: status %d, want 404", rec.Code)
	}
	assertViewerHeaders(t, rec, "404")
}

func TestViewer_OtherRoutesUnaffected(t *testing.T) {
	resetGlobalState()
	mux := newMux()

	rec := viewerGet(mux, http.MethodGet, "/health")
	if rec.Code != http.StatusOK || !strings.Contains(rec.Body.String(), "healthy") {
		t.Fatalf("/health: %d %q", rec.Code, rec.Body.String())
	}
	if rec.Header().Get("Content-Security-Policy") != "" {
		t.Error("/health must not carry the viewer CSP")
	}
	// /signal without an upgrade is the websocket library's own answer, not the viewer's.
	rec = viewerGet(mux, http.MethodGet, "/signal")
	if rec.Code == http.StatusOK || rec.Header().Get("Content-Security-Policy") != "" {
		t.Errorf("/signal: %d, CSP %q", rec.Code, rec.Header().Get("Content-Security-Policy"))
	}
	for _, target := range []string{"/", "/register", "/connect", "/viewerx"} {
		if rec := viewerGet(mux, http.MethodGet, target); rec.Code != http.StatusNotFound {
			t.Errorf("%s: status %d, want 404", target, rec.Code)
		}
	}
}
