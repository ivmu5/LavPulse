import struct
import unittest

from read_stowed_dump import extract


def fixture():
    dump = bytearray(1024)

    def put(fmt, at, *values):
        struct.pack_into("<" + fmt, dump, at, *values)

    entries = [(7, 2, 128), (6, 168, 144), (4, 112, 320), (9, 32, 464)]
    put("4sIII", 0, b"MDMP", 0, len(entries), 32)
    for i, entry in enumerate(entries):
        put("III", 32 + 12 * i, *entry)
    put("H", 128, 9)
    put("IIQQIIQQ", 152, 0xC000027B, 0, 0, 0x4010, 2, 0, 0x1000, 1)
    put("I", 320, 1)
    put("QIIIIIIII", 324, 0x4000, 0x1000, 0, 0, 496, 0xFEEF04BD, 0, 0x30001, 0x80000)
    name = r"C:\private\Microsoft.UI.Xaml.dll".encode("utf-16-le")
    put("I", 496, len(name))
    dump[500:500 + len(name)] = name
    put("QQQQ", 464, 1, 768, 0x1000, 128)
    put("Q", 768, 0x1010)
    put("I4sIIQIIQI", 784, 56, b"20ES", 0x80004002, 1, 0x402A, 8, 2, 0x1050, 0)
    put("QQ", 848, 0x402A, 0x4030)
    return dump


class StowedDumpChecks(unittest.TestCase):
    def test_extracts_only_hresult_and_module_offsets(self):
        result = extract(fixture())
        self.assertEqual("0xC000027B", result["exceptionCode"])
        self.assertEqual({"module": "Microsoft.UI.Xaml.dll", "version": "3.1.8.0", "rva": "0x10"}, result["fault"])
        self.assertEqual("0x80004002", result["stowed"][0]["hresult"])
        self.assertEqual(["0x2A", "0x30"], [frame["rva"] for frame in result["stowed"][0]["stack"]])

    def test_rejects_truncated_ranges(self):
        with self.assertRaisesRegex(ValueError, "Truncated memory range"):
            extract(fixture()[:850])


if __name__ == "__main__":
    unittest.main()
