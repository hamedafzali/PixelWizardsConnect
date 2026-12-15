/// The router's session-code alphabet: no I, O, 0 or 1 so a code survives being
/// read aloud or typed.
const String codeAlphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';

/// Length of a session code.
const int codeLength = 6;

/// Normalises what a person typed: upper-case, whitespace and dashes removed
/// (same rule as the browser viewer).
String normalizeCode(String raw) =>
    raw.toUpperCase().replaceAll(RegExp(r'[\s-]+'), '');

/// True for a normalised code: exactly [codeLength] characters, all from
/// [codeAlphabet].
bool isValidCode(String code) {
  if (code.length != codeLength) return false;
  for (final unit in code.codeUnits) {
    if (!codeAlphabet.contains(String.fromCharCode(unit))) return false;
  }
  return true;
}
