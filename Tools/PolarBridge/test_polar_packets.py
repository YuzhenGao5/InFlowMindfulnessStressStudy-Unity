"""Offline synthetic checks. Run python -B -m unittest test_polar_packets."""

import unittest

if __package__:
    from .polar_packets import FrameClock, packet_time_hint, decode_ppg
else:
    from polar_packets import FrameClock, packet_time_hint, decode_ppg


EPOCH = 842_456_789_123_456_789
HEADER = b"\x01" + EPOCH.to_bytes(8, "little")
RAW = HEADER + b"\x00"
DELTA = HEADER + b"\x80"
REFERENCE = bytes.fromhex("ffffff 000080 000000 ffff7f")
FIRST = (-1, -8388608, 0, 8388607)


class DecodeTest(unittest.TestCase):
    def test_raw_and_reference_only(self):
        self.assertEqual(decode_ppg(RAW + REFERENCE + bytes(12)), [FIRST, (0, 0, 0, 0)])
        self.assertEqual(decode_ppg(DELTA + REFERENCE), [FIRST])

    def test_multiple_blocks_unaligned_signed_deltas(self):
        # Two 3-bit rows: [+3,-1,-4,0] and [0,+2,+1,-3]. First
        # row uses 12 bits, so the second row begins in the middle of a byte.
        blk1 = bytes.fromhex("03 02 3b 01 a5")
        # One 1-bit row [-1, 0, 0, -1], then a new byte-aligned block.
        blk2 = bytes.fromhex("01 01 09")
        blk3 = bytes.fromhex("08 01 80 7f ff 00")
        packet = DELTA + bytes(12) + blk1 + blk2 + blk3
        expected = [(0, 0, 0, 0), (3, -1, -4, 0), (3, 1, -3, -3),
                    (2, 1, -3, -4), (-126, 128, -4, -4)]
        self.assertEqual(decode_ppg(bytearray(packet)), expected)

    def test_multibyte_delta_and_channel_order(self):
        row = bytes.fromhex("800000 10ffff 9b0100 ffffff")
        block = bytes.fromhex("10 01 0080 ff7f 1e00 feff")
        self.assertEqual(decode_ppg(DELTA + row + block),
                         [(128, -240, 411, -1), (-32640, 32527, 441, -3)])

    def test_bad_notifications(self):
        head = DELTA + REFERENCE
        cases = [None, [], "bad", b"", RAW, RAW + bytes(11), RAW + bytes(13),
                 DELTA + bytes(11), b"\x02" + head[1:], HEADER + b"\x81" + REFERENCE,
                 head + b"\x02", head + bytes([0, 5]), head + bytes([1, 0]),
                 head + bytes([33, 2]) + bytes(33), head + bytes([5, 1, 0, 0]),
                 head + bytes([4, 1, 0, 0, 4, 1, 0])]
        for packet in cases:
            with self.subTest(packet=packet), self.assertRaises(ValueError):
                decode_ppg(packet)


class ClockTest(unittest.TestCase):
    def test_first_and_contiguous(self):
        clock = FrameClock(55)
        times, gap = clock.observe(EPOCH, 4)
        self.assertEqual(gap, 0)
        self.assertEqual(times, [EPOCH - 54545455, EPOCH - 36363636, EPOCH - 18181818, EPOCH])
        times, gap = clock.observe(EPOCH + 55000002, 3)
        self.assertEqual(gap, 0)
        self.assertEqual(times, [EPOCH + 18333334, EPOCH + 36666668, EPOCH + 55000002])

    def test_realistic_cadence_and_missing_frame(self):
        clock = FrameClock(55.0)
        actual = 18_282_000
        end = EPOCH
        clock.observe(end, 40)
        for count in (42, 40, 60, 39):
            end += actual * count
            t, gap = clock.observe(end, count)
            self.assertEqual(gap, 0)
            self.assertEqual(t, list(range(end-(count-1)*actual, end+1, actual)))
        # 41 samples dropped. No values may be invented in that gap.
        t, gap = clock.observe(end + (41+39)*actual, 39)
        self.assertEqual(gap, 41)
        self.assertEqual(t[0], end + 42*actual)
        self.assertEqual(len(t), 39)
        end = t[-1]
        t, gap = clock.observe(end + 41*actual, 40)
        self.assertEqual(gap, 1)
        self.assertEqual(t[0], end + 2*actual)

    def test_clock_resets_overlap_and_jump(self):
        for difference in (-1000000000, 0, 5000000, 40000000000):
            with self.subTest(difference=difference):
                clock = FrameClock(50)
                clock.observe(EPOCH, 3)
                end = EPOCH + difference
                t, gap = clock.observe(end, 3)
                self.assertEqual(gap, -1)
                self.assertEqual(t, [end - 40000000, end - 20000000, end])
                self.assertEqual(clock.observe(end + 20000000, 1), ([end + 20000000], 0))

    def test_invalid_arguments_never_update_state(self):
        for hz in (0, -1, True, None, float('nan'), float('inf')):
            with self.subTest(hz=hz), self.assertRaises(ValueError):
                FrameClock(hz)
        clock = FrameClock(55)
        clock.observe(EPOCH, 12)
        for end, count in ((-1, 1), (2**64, 2), (1, 10), (EPOCH, 0), (EPOCH, 1000000),
                           (EPOCH, True), (None, 1), (1.1, 1)):
            with self.subTest(end=end, count=count), self.assertRaises(ValueError):
                clock.observe(end, count)
        self.assertEqual(clock.observe(EPOCH + 10**9, 55)[1], 0)


class TestTimeHint(unittest.TestCase):
    def test_no_state_between_notifications(self):
        self.assertEqual(packet_time_hint(50000, EPOCH, EPOCH - 18282000), 31718)
        self.assertEqual(packet_time_hint(12000, EPOCH, EPOCH), 12000)

    def test_packet_span(self):
        clock = FrameClock(55)
        stamps, _ = clock.observe(EPOCH, 40)
        hints = [packet_time_hint(7000000, EPOCH, t) for t in stamps]
        self.assertEqual(hints[-1], 7000000)
        self.assertTrue(all(a < b for a, b in zip(hints, hints[1:])))


if __name__ == "__main__":
    unittest.main()
