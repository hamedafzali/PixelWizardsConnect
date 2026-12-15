/// .NET `DateTime.Ticks` conversion: 100 ns units since 0001-01-01 UTC.
library;

/// Ticks at the Unix epoch (1970-01-01T00:00:00Z).
const int unixEpochTicks = 621355968000000000;

/// Ticks per microsecond (a tick is 100 ns).
const int ticksPerMicrosecond = 10;

/// Largest valid `DateTime.Ticks` value (9999-12-31T23:59:59.9999999).
const int maxDateTimeTicks = 3155378975999999999;

/// UTC [DateTime] to .NET ticks. Sub-microsecond precision is not representable.
int ticksFromDateTime(DateTime value) =>
    unixEpochTicks + value.toUtc().microsecondsSinceEpoch * ticksPerMicrosecond;

/// .NET ticks to a UTC [DateTime] (truncated to microseconds).
DateTime dateTimeFromTicks(int ticks) => DateTime.fromMicrosecondsSinceEpoch(
      (ticks - unixEpochTicks) ~/ ticksPerMicrosecond,
      isUtc: true,
    );

/// Current time as .NET ticks.
int nowTicks() => ticksFromDateTime(DateTime.now());
