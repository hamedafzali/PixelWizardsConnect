/// SDP helper: prefer H.264 Constrained Baseline 3.1 for video. Pure Dart.
library;

/// The profile-level-id PROTOCOL.md requires (Constrained Baseline, level 3.1).
const String h264ProfileLevelId = '42e01f';

final RegExp _rtpmapH264 =
    RegExp(r'^a=rtpmap:(\d+) H264/90000', caseSensitive: false);
final RegExp _fmtp = RegExp(r'^a=fmtp:(\d+) (.*)$');

/// Reorders the payload types on every `m=video` line so H.264 with
/// `profile-level-id=42e01f` comes first (packetization-mode=1 before other
/// modes), then other H.264 payloads, then everything else in its original
/// order. Nothing is added or removed, so the result describes the same codecs;
/// an SDP without H.264 is returned unchanged.
String preferH264(String sdp) {
  final eol = sdp.contains('\r\n') ? '\r\n' : '\n';
  final lines = sdp.split(eol);
  final out = <String>[];
  var i = 0;
  while (i < lines.length) {
    if (!lines[i].startsWith('m=video ')) {
      out.add(lines[i++]);
      continue;
    }
    var end = i + 1;
    while (end < lines.length && !lines[end].startsWith('m=')) {
      end++;
    }
    final section = lines.sublist(i, end);
    out.add(_reorderMediaLine(section));
    out.addAll(section.skip(1));
    i = end;
  }
  return out.join(eol);
}

String _reorderMediaLine(List<String> section) {
  final header = section.first;
  final parts = header.split(' ');
  if (parts.length < 5) return header;
  final payloads = parts.sublist(3);

  final h264 = <String>{};
  final fmtp = <String, String>{};
  for (final line in section) {
    final r = _rtpmapH264.firstMatch(line);
    if (r != null) h264.add(r.group(1)!);
    final f = _fmtp.firstMatch(line);
    if (f != null) fmtp[f.group(1)!] = f.group(2)!.toLowerCase();
  }
  if (h264.isEmpty) return header;

  int rank(String pt) {
    if (!h264.contains(pt)) return 3;
    final params = fmtp[pt] ?? '';
    if (!params.contains('profile-level-id=$h264ProfileLevelId')) return 2;
    return params.contains('packetization-mode=1') ? 0 : 1;
  }

  // List.sort is not guaranteed stable, so break ties on the original index.
  final indexed = [for (var n = 0; n < payloads.length; n++) (n, payloads[n])];
  indexed.sort((a, b) {
    final c = rank(a.$2).compareTo(rank(b.$2));
    return c != 0 ? c : a.$1.compareTo(b.$1);
  });
  return [...parts.sublist(0, 3), for (final p in indexed) p.$2].join(' ');
}
