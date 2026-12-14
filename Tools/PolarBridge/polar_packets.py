"""Polar Verity Sense online PMD type-0 PPG, in device time.

Wire format follows polarofficial/polar-ble-sdk, Android PpgData,
BlePMDClient.parseDeltaFramesAll and PmdTimeStampUtils. Device timestamps
are not host UTC. A separate clock mapping is needed for Unity labels.
"""

from fractions import Fraction


_NS = 1_000_000_000
_HEADER = 10
_ROW = 12
_Sample = tuple[int, int, int, int]


def _read_row(packet: bytes, start: int) -> _Sample:
    # Even at 22-bit sensor resolution, type 0 transmits signed 24-bit words.
    a, b, c, d = (int.from_bytes(packet[i:i+3], "little", signed=True)
                  for i in range(start, start+_ROW, 3))
    return a, b, c, d


def decode_ppg(packet: bytes) -> list[_Sample]:
    """Return (PPG0, PPG1, PPG2, ambient) rows or reject the entire notification."""
    if not isinstance(packet, (bytes, bytearray)) or len(packet) < _HEADER + _ROW:
        raise ValueError("Incomplete PPG frame")
    if packet[0] != 0x01 or packet[9] not in (0, 0x80):
        raise ValueError("Expected online PMD PPG type 0 or compressed type 0")
    if packet[9] == 0:
        if (len(packet) - _HEADER) % _ROW:
            raise ValueError("Incomplete raw PPG sample")
        return [_read_row(packet, i) for i in range(_HEADER, len(packet), _ROW)]

    # The absolute reference is also sample zero. Subsequent blocks can change
    # delta width. They start on byte boundaries and share the running value.
    rows = [_read_row(packet, _HEADER)]
    pos = _HEADER + _ROW
    while pos < len(packet):
        if len(packet) - pos < 2:
            raise ValueError("Truncated delta header")
        width, count = packet[pos:pos+2]
        pos += 2
        if not (1 <= width <= 32) or count == 0:
            raise ValueError("Invalid PPG delta width or count")
        end = pos + (width * count * 4 + 7) // 8
        if end > len(packet):
            raise ValueError("Truncated PPG delta payload")
        packed = int.from_bytes(packet[pos:end], "little")
        pos = end
        sign = 1 << (width - 1)
        mask = (1 << width) - 1
        for _ in range(count):
            values = []
            for previous in rows[-1]:
                # Signed two's-complement deltas, least-significant bit first.
                delta = ((packed & mask) ^ sign) - sign
                packed >>= width
                values.append(previous + delta)
            rows.append((values[0], values[1], values[2], values[3]))
    return rows


def packet_time_hint(rx_us, last_ns, stamp_ns):
    """Legacy pipe field only. Unity owns synchronization for both devices."""
    return rx_us - (last_ns - stamp_ns) // 1000


class FrameClock:
    """Reconstruct sample times from packet end stamps within one BLE session.

    The first frame is anchored to its own last sample at the nominal rate.
    For a contiguous frame, interpolate between consecutive device end stamps,
    retaining the last measured cadence for gap detection. A loss or clock
    jump starts a new segment. Never insert samples or stretch across a gap.
    """

    def __init__(self, rate_hz: int | float):
        if type(rate_hz) not in (int, float) or not 0 < rate_hz <= _NS:
            raise ValueError("Invalid nominal sample rate")
        self._nominal = Fraction(_NS) / Fraction(rate_hz)
        self._period = self._nominal
        self._last = None

    def observe(self, last_ns: int, count: int) -> tuple[list[int], int]:
        """Return device nanoseconds and estimated missing samples before frame.

        The second value is zero on the first/continuous packet, positive
        for an estimated loss, -1 on a reset, overlap or jump over 30 seconds.
        A -1 requires the caller to start a new device-to-host time mapping.
        """
        if type(last_ns) is not int or not 0 <= last_ns < 2**64:
            raise ValueError("Expected unsigned device timestamp in nanoseconds")
        if type(count) is not int or not 1 <= count <= 1024:
            # Even 1-bit deltas require 4 bits per sample in a BLE notification.
            raise ValueError("Invalid sample count for a single PPG notification")
        period = self._period
        missing = 0
        if self._last is not None:
            elapsed = last_ns - self._last
            extra = elapsed - count * period
            # The actual sensor rate can differ slightly from its nominal
            # value, e.g. 54.7 Hz at the 55 Hz setting. Allow that deviation
            # on the first long packet before we have a measured cadence.
            tolerance = period / 2
            if period == self._nominal:
                tolerance = max(tolerance, count * period / 100)
            if elapsed <= 0 or extra < -tolerance or extra > 30 * _NS:
                missing = -1
                period = self._nominal
            elif extra > tolerance:
                missing = max(1, round(extra / period))
            else:
                period = Fraction(elapsed, count)
        # Keep the epoch-scale integer separate from the rounded offset. A
        # floating-point sum would lose nanoseconds at large epoch values.
        num, den = period.as_integer_ratio()
        times = [last_ns - (i * num + den // 2) // den for i in range(count-1, -1, -1)]
        if times[0] < 0:
            raise ValueError("PPG frame starts before the device epoch")
        self._last = last_ns
        if missing == -1:
            self._period = self._nominal
        elif not missing and abs(period - self._nominal) <= self._nominal / 50:
            self._period = period
        return times, missing
