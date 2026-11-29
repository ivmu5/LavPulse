import unittest
from sample_android import frame_durations, memory, quantile


class AndroidSamplingTests(unittest.TestCase):
    def test_selects_new_valid_frames(self):
        single_window = """---PROFILEDATA---
Flags,IntendedVsync,FrameCompleted,Other
0,100,2000100,0
0,101,4000101,0
1,102,3000102,0
0,103,9223372036854775807,0
0,104,1,0
---PROFILEDATA---
"""
        frames, since = frame_durations(single_window + single_window, 100)
        self.assertEqual(([4.0], 101), (frames, since))
        self.assertEqual(([], 101), frame_durations(single_window, since))

    def test_missing_versions_and_statistics(self):
        self.assertEqual(("", ""), memory("TOTAL 100"))
        self.assertEqual(("42", "120"), memory("TOTAL PSS: 42     TOTAL RSS: 120"))
        self.assertEqual("", quantile([], .99))
        self.assertEqual(3, quantile([1, 2, 3], .95))


if __name__ == "__main__":
    unittest.main()
