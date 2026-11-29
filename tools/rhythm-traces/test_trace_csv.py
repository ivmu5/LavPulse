from io import BytesIO, StringIO
import unittest

import numpy as np

from trace_csv import FIXED, pack, to_csv, unpack


class TraceTests(unittest.TestCase):
    def test_float_bits_and_exact_coordinate_clock(self):
        source = StringIO(
            "frame,low,mid\n9007199254740993,-0,1.17549435e-38\n9007199254741473,1.40129846e-45,0.333333343\n"
        )
        binary = b"".join(pack(source))
        header, first, step, values = unpack(BytesIO(binary))
        self.assertEqual((header, first, step), ("frame,low,mid", 9007199254740993, 480))
        np.testing.assert_array_equal(values.view("<u4"), [[0x80000000, 0x00800000], [1, 0x3EAAAAAB]])
        restored = StringIO()
        to_csv(restored, header, first, step, values)
        self.assertEqual(b"".join(pack(StringIO(restored.getvalue()))), binary)

    def test_empty_table(self):
        binary = b"".join(pack(StringIO("window,40,40.5\n")))
        self.assertEqual(unpack(BytesIO(binary))[-1].shape, (0, 2))

    def test_rejects_damaged_or_oversized_payloads(self):
        binary = b"".join(pack(StringIO("frame,peak\n0,0.125\n480,0.25\n")))
        changed = bytearray(binary)
        changed[-33] ^= 1
        oversized = FIXED.pack(b"LPTR", 1, 1, 1_000_000, 512, 0, 480, 1)
        for invalid in (binary[:-1], binary + b"\0", changed, oversized):
            with self.subTest(payload_size=len(invalid)), self.assertRaises(ValueError):
                unpack(BytesIO(invalid))

    def test_rejects_irregular_or_nonfinite_csv(self):
        for text in (
            "frame,x\n0,0\n480,0\n481,0\n",
            "frame,x\n0,inf\n",
            "frame,x\n0,0\n0,0\n",
            "frame,x\n9223372036854775808,0\n",
        ):
            with self.subTest(trace=text), self.assertRaises(ValueError):
                pack(StringIO(text))


if __name__ == "__main__":
    unittest.main()
