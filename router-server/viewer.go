package main

import (
	"bytes"
	"embed"
	"net/http"
	"path"
	"strings"
	"time"
)

// The browser viewer ("Pro Workbench") is a set of plain static files embedded in the binary and
// served from the router's own origin at /viewer/. Same origin as /signal means no CORS, one
// deploy, and a Content-Security-Policy that can forbid every third-party source. The test
// directory (viewer/tests) is deliberately not matched by these patterns and is never served.
//
//go:embed viewer/*.html viewer/*.css viewer/*.js
var viewerFiles embed.FS

// viewerCSP allows only this origin's own scripts and styles: no inline code, no CDN, no framing.
const viewerCSP = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' blob: data:; " +
	"media-src 'self' blob:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'"

var viewerContentTypes = map[string]string{
	".html": "text/html; charset=utf-8",
	".css":  "text/css; charset=utf-8",
	".js":   "text/javascript; charset=utf-8",
}

func setViewerHeaders(h http.Header) {
	h.Set("Content-Security-Policy", viewerCSPFor(viewerAIOrigins))
	h.Set("X-Content-Type-Options", "nosniff")
	h.Set("Referrer-Policy", "no-referrer")
	h.Set("Cache-Control", "no-cache")
}

// handleViewerRedirect sends /viewer to /viewer/ so relative asset URLs resolve.
func handleViewerRedirect(w http.ResponseWriter, r *http.Request) {
	setViewerHeaders(w.Header())
	http.Redirect(w, r, "/viewer/", http.StatusMovedPermanently)
}

// handleViewer serves one embedded file. Only the flat set of embedded files is reachable: any
// name with a subdirectory, a dot-dot or a non-allowed extension is a 404, never a directory listing.
func handleViewer(w http.ResponseWriter, r *http.Request) {
	setViewerHeaders(w.Header())
	if r.Method != http.MethodGet && r.Method != http.MethodHead {
		w.Header().Set("Allow", "GET, HEAD")
		http.Error(w, "method not allowed", http.StatusMethodNotAllowed)
		return
	}
	name := strings.TrimPrefix(r.URL.Path, "/viewer/")
	if name == "config.json" {
		handleViewerConfig(w, r)
		return
	}
	if name == "" {
		name = "index.html"
	}
	if strings.ContainsAny(name, "/\\") || strings.Contains(name, "..") {
		http.NotFound(w, r)
		return
	}
	ctype, ok := viewerContentTypes[path.Ext(name)]
	if !ok {
		http.NotFound(w, r)
		return
	}
	data, err := viewerFiles.ReadFile("viewer/" + name)
	if err != nil {
		http.NotFound(w, r)
		return
	}
	w.Header().Set("Content-Type", ctype)
	http.ServeContent(w, r, name, time.Time{}, bytes.NewReader(data))
}
