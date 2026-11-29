"""Small deterministic checks of split and phase descriptors (unittest)."""
import json
import tempfile
import unittest
import zipfile
from pathlib import Path

import numpy as np
import pandas as pd
from train_ranker import (TOLERANCES, TARGET_COLUMN, artist_group, index_reports, load_reports,
                          phase_trace, phase_features, split_test)
from rhythm_metrics import series_counts, timing_errors


class RankingTests(unittest.TestCase):
    def test_timing_and_sparse_series(self):
        beats, taps = np.array([0, 4800]), np.array([4800])
        self.assertEqual(series_counts(beats, taps, 4800, 48000), (1, 2, 1))
        np.testing.assert_array_equal(timing_errors(beats, taps, 4800), [0])
        # Choosing the individually closest pair first would lose one match.
        np.testing.assert_array_equal(timing_errors(np.array([0, 3000]), np.array([2500, 5500]), 3000),
                                      [2500, 2500])
        self.assertEqual(series_counts(np.array([0, 48000, 240000]), np.array([0, 240000]), 1440, 48000),
                         (2, 2, 2))
        self.assertEqual(TOLERANCES[TARGET_COLUMN], 70)

    def test_cumulative_split(self):
        train, dev, test = {"a": None}, {"b": None}, {"b": None, "c": None}
        with self.assertRaises(ValueError):
            split_test(train, dev, test, False)
        self.assertEqual(split_test(train, dev, test, True), ({"c": None}, ["b"]))
        with self.assertRaises(ValueError):
            split_test(train, train, test, True)

    def test_fixed_observation_window_preserves_the_denominator(self):
        taps = np.array([48_000])
        beats = np.array([46_560, 50_400, 100_000])
        self.assertEqual(series_counts(beats, taps, 1_440, 48_000), (1, 1, 1))
        self.assertEqual(series_counts(beats, taps, 2_400, 48_000), (1, 2, 1))

        for tolerance in (1_440, 2_400, 3_360, 4_800, 8_640):
            self.assertEqual(series_counts(beats, taps, tolerance, 48_000,
                                            observation_padding=8_640), (1, 2, 1))

    def test_cumulative_archives_are_split_before_features_are_loaded(self):
        known, updated, unavailable = ("A" * 64, "B" * 64, "C" * 64)
        with tempfile.TemporaryDirectory() as directory:
            older = Path(directory) / "older.zip"
            newer = Path(directory) / "newer.zip"
            with zipfile.ZipFile(older, "w") as archive:
                write_track(archive, "1", known, "Known without fresh diagnostics")
                write_track(archive, "2", updated.lower(), "Earlier copy")
            with zipfile.ZipFile(newer, "w") as archive:
                write_track(archive, "1", updated, "Updated copy")
                write_track(archive, "2", unavailable, "Unavailable")
                prefix = "tracks/1/diagnostics/"
                archive.writestr(prefix + "metadata.txt", "Sample rate: 48000; total PCM frames: 96000")
                archive.writestr(prefix + "rhythm-events.csv",
                                 "frame,strength,kick_proxy,snare_proxy,hat_proxy,bass_tail_proxy\n"
                                 "0,1,1,0,0,0\n")
                archive.writestr(prefix + "audit-baseline-beats.csv", "frame\n0\n24000\n48000\n72000\n")
            train, _ = index_reports([older])
            train.pop(updated)
            test, replaced = index_reports([older, newer])
            self.assertEqual(replaced, [updated])
            test, excluded = split_test(train, {}, test, True)
            self.assertEqual(excluded, [known])
            tracks, skipped = load_reports(test)
            self.assertEqual(list(tracks), [updated])
            self.assertEqual(tracks[updated][0], "Updated copy")
            self.assertEqual([row[0] for row in tracks[updated][1]], ["audit-baseline"])
            self.assertEqual(list(skipped), [unavailable])
            self.assertIn("metadata.txt", skipped[unavailable])
            self.assertEqual(load_reports(test, with_phase=True)[0], {})

    def test_duplicate_in_one_archive_is_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "duplicate.zip"
            with zipfile.ZipFile(path, "w") as archive:
                write_track(archive, "1", "A" * 64, "First entry")
                write_track(archive, "2", "A" * 64, "Second entry")
            with self.assertRaisesRegex(ValueError, "Duplicate track SHA-256 within"):
                index_reports([path])

    def test_artist_group(self):
        self.assertEqual(artist_group({"Artist": " BEARWOLF "}), "bearwolf")
        self.assertEqual(artist_group({"Title": "bearwolf - Track"}), "bearwolf")
        self.assertEqual(artist_group({"Title": "Unknown"}), "<unknown>")

    def test_constant_zero_phase(self):
        frames = np.arange(301) * 480
        def data(bands):
            return pd.DataFrame({"frame": frames, **{str(k): np.zeros(len(frames)) for k in range(bands)}})
        flux, energy = data(5), data(3)
        trace = phase_trace(flux, energy)
        self.assertEqual(trace.shape, (301, 8))
        self.assertTrue(np.array_equal(phase_features(np.arange(5) * 24000, trace), np.zeros(16)))
        with self.assertRaises(ValueError):
            phase_trace(flux.iloc[1:], energy)


def write_track(archive, folder, ident, title):
    archive.writestr(f"tracks/{folder}/annotations.json", json.dumps([{
        "Id": ident, "Title": title, "BeatTaps": [{"Frame": frame} for frame in (0, 24000, 48000, 72000)]
    }]))


if __name__ == "__main__":
    unittest.main()
