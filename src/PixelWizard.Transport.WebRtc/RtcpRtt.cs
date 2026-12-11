namespace PixelWizard.Transport.WebRtc
{
    /// <summary>
    /// Round-trip time from an RTCP reception report (RFC 3550 6.4.1): RTT = now - LSR - DLSR, all in the 32-bit
    /// "middle of NTP" format (16.16 fixed point seconds). Pure, so it is tested without a connection.
    /// </summary>
    internal static class RtcpRtt
    {
        private static readonly DateTime NtpEpoch = new(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        /// <summary>The middle 32 bits of the NTP timestamp for <paramref name="utc"/>.</summary>
        public static uint ToCompactNtp(DateTime utc)
        {
            double seconds = (utc.ToUniversalTime() - NtpEpoch).TotalSeconds;
            return unchecked((uint)(long)(seconds * 65536.0));
        }

        /// <summary>
        /// Milliseconds, or null when the numbers are not credible (a zero LSR means no sender report was seen yet;
        /// a negative or very large result means a clock or report mix-up).
        /// </summary>
        public static double? Compute(uint nowCompact, uint lastSr, uint delaySinceLastSr)
        {
            if (lastSr == 0) return null;
            uint rtt = unchecked(nowCompact - lastSr - delaySinceLastSr);
            double ms = rtt * 1000.0 / 65536.0;
            // A wrapped (negative) difference lands above 2^31 units, far beyond a minute.
            return ms <= 60_000 ? ms : null;
        }
    }
}
