"""Configuration checks use only synthetic values and never contact a host."""

import io
import os
import zipfile
import unittest
from unittest.mock import patch

from distribution import approved_endpoint, verify_android_signer, verify_identity_boundary


class DistributionTest(unittest.TestCase):
    def test_endpoint_must_match_the_independent_environment_setting(self):
        host = ".".join(["garage", "example", "org"])
        url = "https://" + host + "/api"
        with patch.dict(os.environ, {"PRODUCTION_APPROVED_GARAGE_HOST": host}, clear=True):
            approved_endpoint("production", url)
            approved_endpoint("production", url + "/")
            for wrong in ("", url.replace("https", "http"), url + "/other", url.replace("garage", "staging"), url + "?x"):
                with self.assertRaises(SystemExit):
                    approved_endpoint("production", wrong)
            with self.assertRaises(SystemExit):
                approved_endpoint("staging", url)

    def test_android_has_only_garage_sign_in_and_no_account_registration(self):
        with zipfile.ZipFile(io.BytesIO(), "w") as archive:
            archive.writestr("classes.dex", b"identity/app/start")
            verify_identity_boundary(archive)
            archive.writestr("AndroidManifest.xml", "/accept-invitation".encode("utf-16le"))
            with self.assertRaises(SystemExit):
                verify_identity_boundary(archive)
        with zipfile.ZipFile(io.BytesIO(), "w") as archive:
            archive.writestr("classes.dex", b"garage-web-production")
            with self.assertRaises(SystemExit):
                verify_identity_boundary(archive)

    def test_android_certificate_is_required_and_all_signers_must_match(self):
        digest = "a0" * 32
        other = "af" * 32
        numbered = "Signer #1 certificate SHA-256 digest: " + digest
        scheme = "V3.0 Signer: certificate SHA-256 digest: " + digest
        verify_android_signer(numbered, digest)
        verify_android_signer(scheme, digest)
        for report in ("", scheme.replace(digest, other), numbered + "\n" + scheme.replace(digest, other)):
            with self.assertRaises(SystemExit):
                verify_android_signer(report, digest)

    def test_reserved_or_malformed_settings_cannot_authorize_a_build(self):
        for host in ("", "example.invalid", "garage.test", "localhost", "127.0.0.1", "one..two", "bad:443", "a.b/extra"):
            with patch.dict(os.environ, {"STAGING_APPROVED_GARAGE_HOST": host}, clear=True):
                with self.assertRaises(SystemExit):
                    approved_endpoint("staging", "https://" + host + "/api")


if __name__ == "__main__":
    unittest.main()
