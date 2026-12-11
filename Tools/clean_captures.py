#!/usr/bin/env python3
"""Delete captures that don't contain a full 8x8 chessboard (7x7 inner corners)."""

import glob
import os
import sys

import cv2

folder = sys.argv[1] if len(sys.argv) > 1 else "Captures"
PATTERN = (7, 7)

removed = 0
for path in sorted(glob.glob(os.path.join(folder, "*.png"))):
    gray = cv2.imread(path, cv2.IMREAD_GRAYSCALE)
    found, _ = cv2.findChessboardCornersSB(gray, PATTERN)
    if not found:
        os.remove(path)
        removed += 1

print(f"Removed {removed} images without a board.")
