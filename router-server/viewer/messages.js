// Plain-language copy for every way a session can fail or end (DESIGN-SYSTEM P4: name what
// happened, what it means, what to try). Signaling error codes are from docs/SIGNALING.md.
// This file is the only place user-facing failure text lives; nothing here includes peer text.

const FAILURES = {
  'code-unknown': ['That code was not found.', 'Check the six characters with the person you are helping. A code stops working after 30 minutes.'],
  'code-used': ['Someone has already joined with that code.', 'A code works once. Ask the host to start sharing again to get a new one.'],
  'rate-limited': ['Too many tries in a short time.', 'Wait a minute, then enter the code again.'],
  'timeout': ['The router did not hear from this page in time.', 'Reload the page and try again.'],
  'bad-message': ['The router could not understand this page.', 'Reload the page. If it keeps happening, the router may be a different version.'],
  'unsupported-version': ['This page and the router speak different versions.', 'Reload the page. If it keeps happening, ask the person who runs the router to update it.'],
  'too-large': ['The router rejected a message as too large.', 'Reload the page and try again.'],
  'resume-rejected': ['The router rejected the connection.', 'Reload the page and try again.'],
  'signal-unreachable': ['Could not reach the router.', 'Check your connection. If the page loads but this keeps happening, the router may not allow this address: the person who runs it must add it to SIGNAL_ALLOWED_ORIGINS.'],
  'peer-left': ['The host closed the connection before it finished starting.', 'Ask them to start sharing again, then enter the new code.'],
  'ice-failed': ['Could not make a direct connection to the host.', 'A firewall or network may be blocking it, and the relay server (TURN) could not be used. Try another network, or ask the person who runs the router to check TURN.'],
  'negotiation-failed': ['Could not set up the connection with the host.', 'Try again. If it keeps happening, the host app may be a different version.'],
  'protocol': ['The host sent something this page could not understand, so the connection was closed.', 'Try again. If it keeps happening, the host app may be a different version.'],
  'hello-rejected': ['The host app is not compatible with this viewer.', 'Ask them to update their PixelWizard Connect app, then try again.'],
  'handshake-failed': ['The host refused the connection.', 'Ask them to start sharing again, then enter the new code.'],
  'host-unanswered': ['The host did not answer.', 'Their app may be an older, incompatible version. Ask them to update it and try again.'],
  'host-denied': ['The host did not allow the connection.', 'They may have chosen Deny, closed the window, or stopped sharing. Ask them, then try again.'],
};

const ENDINGS = {
  'host-ended': ['The host stopped sharing.', 'The session is over.'],
  'host-disconnected': ['The connection to the host was lost.', 'They may have closed the app or lost their network. Enter a new code to reconnect.'],
  'connection-lost': ['The connection to the host was lost.', 'Check both networks. Enter a new code to reconnect.'],
  'host-denied': FAILURES['host-denied'],
};

const GENERIC = ['Something went wrong.', 'Try again.'];

/** @returns {{title: string, detail: string}} */
export function describeFailure(reason) {
  const [title, detail] = FAILURES[reason] ?? GENERIC;
  return { title, detail };
}

export function describeEnding(reason) {
  const [title, detail] = ENDINGS[reason] ?? FAILURES[reason] ?? GENERIC;
  return { title, detail };
}

export const WAITING_FOR_HOST = 'Waiting for the host to allow…';
export const NO_DRAWING_SUPPORT = "The host's app doesn't support drawing yet";
