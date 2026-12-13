"""Synthetic enrollment only. Run with the same Windows Python as the helper."""
import base64
import hashlib
from pathlib import Path
import sys
import tempfile
import unittest
from urllib.parse import parse_qs, urlsplit

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import monitor_enroll as enroll


class EnrollmentTests(unittest.TestCase):
    seed = b"12345678901234567890"

    def test_scan_and_verify_rfc6238_vector(self):
        pixels = enroll.qr_pixels(self.seed)
        result = enroll.cv2.QRCodeDetector().detectAndDecode(pixels)[0]
        uri = urlsplit(result)
        self.assertEqual((uri.scheme, uri.netloc, uri.path), ("otpauth", "totp", "/Nibras:Monitoring"))
        query = parse_qs(uri.query)
        self.assertEqual(base64.b32decode(query["secret"][0]), self.seed)
        self.assertTrue(enroll.verify(self.seed, "287082", 59))
        self.assertFalse(enroll.verify(self.seed, "287082", 120))
        self.assertFalse(enroll.verify(self.seed, "94287082", 59))

    def test_local_protection_and_server_contract(self):
        password = "Synthetic test only 2026!"
        data = enroll.settings("synthetic", password, self.seed)
        fields = dict(line.split(b"=", 1) for line in data.splitlines())
        self.assertNotIn(password.encode(), data)
        self.assertEqual(fields[b"MonitoringAuth__TotpSecret"], base64.b32encode(self.seed))
        salt, digest = map(base64.b64decode, fields[b"MonitoringAuth__PasswordHash"].split(b"."))
        self.assertEqual(len(salt), 16)
        self.assertEqual(digest, hashlib.pbkdf2_hmac("sha256", password.encode(), salt, 600000))
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "test.dpapi"
            enroll.save_private(path, data)
            self.assertNotIn(data, path.read_bytes())
            self.assertEqual(enroll.win32crypt.CryptUnprotectData(path.read_bytes(), None, None, None, 1)[1], data)
            with self.assertRaises(FileExistsError):
                enroll.save_private(path, data)

    def test_invalid_inputs_are_rejected(self):
        for name, password in [("test\nother", "x"*32), ("test", "short"), ("test", " "*25)]:
            with self.assertRaises(ValueError):
                enroll.settings(name, password, self.seed)


if __name__ == "__main__":
    unittest.main()
