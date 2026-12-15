import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/webrtc/webrtc.dart';

String _sdp(List<String> videoLines, {String eol = '\r\n'}) => [
      'v=0',
      'm=audio 9 UDP/TLS/RTP/SAVPF 111',
      'a=rtpmap:111 opus/48000/2',
      ...videoLines,
    ].join(eol) +
    eol;

void main() {
  test('moves H264 42e01f packetization-mode=1 to the front', () {
    final input = _sdp([
      'm=video 9 UDP/TLS/RTP/SAVPF 96 97 98 99',
      'a=rtpmap:96 VP8/90000',
      'a=rtpmap:97 H264/90000',
      'a=fmtp:97 level-asymmetry-allowed=1;packetization-mode=0;profile-level-id=42e01f',
      'a=rtpmap:98 H264/90000',
      'a=fmtp:98 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f',
      'a=rtpmap:99 H264/90000',
      'a=fmtp:99 packetization-mode=1;profile-level-id=640c1f',
    ]);
    final out = preferH264(input);
    expect(out, contains('m=video 9 UDP/TLS/RTP/SAVPF 98 97 99 96\r\n'));
    // Only the m= line changed.
    expect(out.replaceFirst('98 97 99 96', '96 97 98 99'), input);
  });

  test('leaves the audio line and unrelated lines alone', () {
    final out = preferH264(_sdp([
      'm=video 9 UDP/TLS/RTP/SAVPF 96 97',
      'a=rtpmap:96 VP8/90000',
      'a=rtpmap:97 H264/90000',
      'a=fmtp:97 packetization-mode=1;profile-level-id=42e01f',
    ]));
    expect(out, contains('m=audio 9 UDP/TLS/RTP/SAVPF 111'));
    expect(out, contains('m=video 9 UDP/TLS/RTP/SAVPF 97 96'));
  });

  test('is a no-op without H264 and for a non-video SDP', () {
    final vp8 = _sdp([
      'm=video 9 UDP/TLS/RTP/SAVPF 96 97',
      'a=rtpmap:96 VP8/90000',
      'a=rtpmap:97 VP9/90000',
    ]);
    expect(preferH264(vp8), vp8);
    expect(preferH264('v=0\r\n'), 'v=0\r\n');
    expect(preferH264(''), '');
  });

  test('keeps an already-preferred order and is idempotent', () {
    final once = preferH264(_sdp([
      'm=video 9 UDP/TLS/RTP/SAVPF 96 97',
      'a=rtpmap:96 VP8/90000',
      'a=rtpmap:97 H264/90000',
      'a=fmtp:97 packetization-mode=1;profile-level-id=42E01F',
    ]));
    expect(once, contains('SAVPF 97 96'));
    expect(preferH264(once), once);
  });

  test('keeps rtx payloads and other H264 profiles behind 42e01f', () {
    final out = preferH264(_sdp([
      'm=video 9 UDP/TLS/RTP/SAVPF 100 101 102 103',
      'a=rtpmap:100 H264/90000',
      'a=fmtp:100 packetization-mode=1;profile-level-id=640c1f',
      'a=rtpmap:101 rtx/90000',
      'a=fmtp:101 apt=100',
      'a=rtpmap:102 H264/90000',
      'a=fmtp:102 packetization-mode=1;profile-level-id=42e01f',
      'a=rtpmap:103 rtx/90000',
      'a=fmtp:103 apt=102',
    ]));
    expect(out, contains('SAVPF 102 100 101 103'));
  });

  test('works with bare LF line endings', () {
    final out = preferH264(_sdp([
      'm=video 9 UDP/TLS/RTP/SAVPF 96 97',
      'a=rtpmap:96 VP8/90000',
      'a=rtpmap:97 H264/90000',
      'a=fmtp:97 packetization-mode=1;profile-level-id=42e01f',
    ], eol: '\n'));
    expect(out, contains('SAVPF 97 96\n'));
    expect(out.contains('\r'), isFalse);
  });
}
