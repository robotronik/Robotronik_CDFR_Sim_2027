#!/usr/bin/env python3
"""Calibrate the camera from chessboard captures and write Captures/calibration.json."""

import glob
import json
import os
import sys

import cv2
import numpy as np

folder = sys.argv[1] if len(sys.argv) > 1 else "Captures"
COLS, ROWS = 7, 7
SQUARE_MM = 50.0

objp = np.zeros((COLS * ROWS, 3), np.float32)
objp[:, :2] = np.mgrid[0:COLS, 0:ROWS].T.reshape(-1, 2) * SQUARE_MM

objpoints, imgpoints = [], []
size = None
for path in sorted(glob.glob(os.path.join(folder, "*.png"))):
    gray = cv2.imread(path, cv2.IMREAD_GRAYSCALE)
    size = (gray.shape[1], gray.shape[0])
    found, corners = cv2.findChessboardCornersSB(gray, (COLS, ROWS))
    if found:
        objpoints.append(objp)
        imgpoints.append(corners.astype(np.float32))

rms, K, dist, _, _ = cv2.calibrateCamera(objpoints, imgpoints, size, None, None)

result = {
    "image_size": list(size),
    "pattern": [COLS, ROWS],
    "square_size_mm": SQUARE_MM,
    "rms": rms,
    "camera_matrix": K.tolist(),
    "dist_coeffs": dist.ravel().tolist(),
}
with open(os.path.join(folder, "calibration.json"), "w") as f:
    json.dump(result, f, indent=2)

print(json.dumps(result, indent=2))
