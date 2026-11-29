import io
import struct
import tempfile
import unittest
import zlib
from pathlib import Path
from trace_blocks import BLOCK, HEADER, convert, read_blocks, restore_csv, write_csv


class TraceBlocksTests(unittest.TestCase):
    def fixture(self, text="frame,score,feature,count,on\n9007199254740991,-0.0,-0.0,-2147483648,1\n"
                           "9007199254740993,1.0000000000000002,1.25,2147483647,0\n", **kwargs):
        stream = io.BytesIO()
        write_csv(io.StringIO(text), stream, ("i64", "f64", "f32", "i32", "bool"),
                  (0, 9007199254740991, 2), block_bytes=kwargs.get("block_bytes", 17))
        return stream.getvalue()

    def test_preserves_typed_values_and_clock(self):
        encoded = self.fixture()
        schema, blocks = read_blocks(io.BytesIO(encoded))
        first, second = list(blocks)
        self.assertEqual((0, 1), (first.first_row, second.first_row))
        self.assertIsNone(first.columns[0])
        self.assertEqual(first.columns[1], struct.pack("<d", -0.0))
        self.assertEqual(first.columns[2], struct.pack("<f", -0.0))
        self.assertEqual(list(second.iter_rows(schema)), [(9007199254740993, 1.0000000000000002, 1.25, 2147483647, False)])
        output = io.StringIO()
        restore_csv(io.BytesIO(encoded), output)
        self.assertIn("9007199254740993,1.0000000000000002,1.25,2147483647,0", output.getvalue())

    def test_irregular_clock_and_header_only(self):
        for text in ("sample,x\n", "sample,x\n-9223372036854775808,1.25\n9223372036854775807,2.5\n"):
            stream = io.BytesIO()
            write_csv(io.StringIO(text), stream, ("i64", "f64"))
            output = io.StringIO()
            restore_csv(io.BytesIO(stream.getvalue()), output)
            self.assertEqual(text, output.getvalue())

    def test_rejects_truncation_damage_and_appended_data(self):
        good = self.fixture()
        _, schema_size = HEADER.unpack_from(good)
        index = HEADER.size + schema_size + BLOCK.size
        damaged = bytearray(good)
        damaged[index] ^= 1
        for bad in (good[:-1], good[:index], damaged, good + b"x"):
            with self.subTest(length=len(bad)):
                with self.assertRaises((ValueError, zlib.error)):
                    restore_csv(io.BytesIO(bad), io.StringIO())

    def test_rejects_disagreeing_clock_and_invalid_limits(self):
        with self.assertRaises(ValueError):
            self.fixture("frame,score,feature,count,on\n123,0,0,0,0\n")
        for value in ("nan", "inf", "1e40"):
            with self.subTest(value=value):
                with self.assertRaises((ValueError, OverflowError)):
                    write_csv(io.StringIO(f"x\n{value}\n"), io.BytesIO(), ("f32",))
        good = bytearray(self.fixture())
        _, schema_size = HEADER.unpack_from(good)
        struct.pack_into("<I", good, HEADER.size + schema_size + 4, 0xFFFFFFFF)
        with self.assertRaises(ValueError):
            restore_csv(io.BytesIO(good), io.StringIO())

    def test_failed_restore_leaves_destination_intact(self):
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory) / "source.lptr"
            destination = Path(directory) / "result.csv"
            destination.write_bytes(b"old")
            source.write_bytes(self.fixture()[:-1])
            with self.assertRaises(ValueError):
                convert(source, destination)
            self.assertEqual(destination.read_bytes(), b"old")
            self.assertEqual(len(list(Path(directory).iterdir())), 2)


if __name__ == "__main__":
    unittest.main()
