"""Reference QR matrices for web/src/lib/qrEncode.test.ts (T-644), made with the independent Python `qrcode` package.

Run: python tests/qr/make-fixtures.py > web/src/lib/qrEncode.fixtures.json
Byte mode, level M, the version qrEncode.ts picks (smallest that holds the text) and every mask pattern for a few texts.
"""
import json
import qrcode
from qrcode.util import QRData, MODE_8BIT_BYTE

TEXTS = [
    "A",
    "https://chat.example.test/chat?join=AbCdEfGhIjKlMnOpQrStUvWxYz012345",
    "Xin chào — nhóm Ăn trưa",
    "https://chat.example.test/" + "x" * 120,
    "https://chat.example.test/" + "y" * 180,
]

cases = []
for text in TEXTS:
    data = text.encode("utf-8")
    for mask in range(8):
        qr = qrcode.QRCode(error_correction=qrcode.constants.ERROR_CORRECT_M, border=0, mask_pattern=mask)
        qr.add_data(QRData(data, mode=MODE_8BIT_BYTE))
        qr.make(fit=True)
        rows = ["".join("1" if dark else "0" for dark in row) for row in qr.get_matrix()]
        cases.append({"text": text, "mask": mask, "version": qr.version, "rows": rows})
print(json.dumps(cases, ensure_ascii=False))
