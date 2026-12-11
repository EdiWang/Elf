import hashlib
import json
import unittest
from unittest.mock import patch

from cleanup_image import Registry


class CleanupTests(unittest.TestCase):
    def setUp(self):
        self.data = {}
        self.deleted = []
        self.tags = ["latest"]
        self.tag_headers = {}
        self.delete_status = 202
        self.shared = self.image("linux/amd64")
        self.old_proof = self.image("old attestation")
        self.old = self.index(self.shared, self.old_proof)
        self.new = self.index(self.index(self.shared), self.image("new attestation"))
        self.latest = self.new
        self.enterContext(patch("cleanup_image.request", side_effect=self.request))
        self.enterContext(patch("builtins.print"))
        self.registry = Registry("ediwang/elf", "test", "pull,push,delete")

    def store(self, manifest):
        data = json.dumps(manifest).encode()
        ref = "sha256:" + hashlib.sha256(data).hexdigest()
        self.data[ref] = data
        return ref

    def image(self, name):
        return self.store({"mediaType": "application/vnd.oci.image.manifest.v1+json", "name": name})

    def index(self, *refs):
        return self.store({
            "mediaType": "application/vnd.oci.image.index.v1+json",
            "manifests": [{"digest": ref} for ref in refs],
        })

    def request(self, host, method, path, authorization):
        if host == "auth.docker.io":
            return 200, {}, b'{"token":"test"}'
        if path.endswith("/tags/list"):
            return 200, self.tag_headers, json.dumps({"tags": self.tags}).encode()
        if method == "HEAD":
            return 200, {"Docker-Content-Digest": self.latest}, b""
        ref = path.split("/")[-1]
        if method == "DELETE":
            self.assertEqual(path, f"/v2/ediwang/elf/manifests/{ref}")
            self.deleted.append(ref)
            return self.delete_status, {}, b""
        return 200, {}, self.data[ref]

    def test_keeps_nested_shared_image_and_deletes_parent_first(self):
        self.registry.cleanup(self.old, self.new)
        self.assertEqual(self.deleted, [self.old, self.old_proof])

    def test_first_or_identical_release(self):
        self.registry.cleanup("none", self.new)
        self.registry.cleanup(self.new, self.new)
        self.assertEqual(self.deleted, [])

    def test_old_root_can_be_a_dependency_of_new_latest(self):
        self.latest = self.index(self.old, self.new)
        self.registry.cleanup(self.old, self.latest)
        self.assertEqual(self.deleted, [])

    def test_protects_subject_of_current_artifact(self):
        proof = self.store({
            "mediaType": "application/vnd.oci.image.manifest.v1+json",
            "subject": {"digest": self.old},
        })
        self.latest = self.index(self.new, proof)
        self.registry.cleanup(self.old, self.latest)
        self.assertEqual(self.deleted, [])

    def test_wrong_build_digest_blocks_deletion(self):
        with self.assertRaises(RuntimeError):
            self.registry.cleanup(self.old, self.shared)
        self.assertEqual(self.deleted, [])

    def test_incomplete_tag_list_blocks_deletion(self):
        self.tag_headers["Link"] = '<next>; rel="next"'
        with self.assertRaises(RuntimeError):
            self.registry.cleanup(self.old, self.new)
        self.assertEqual(self.deleted, [])

    def test_refused_delete_stops_before_children(self):
        self.delete_status = 403
        with self.assertRaisesRegex(RuntimeError, "HTTP 403"):
            self.registry.cleanup(self.old, self.new)
        self.assertEqual(self.deleted, [self.old])

    def test_unexpected_tag_blocks_deletion(self):
        self.tags.append("manual")
        with self.assertRaises(RuntimeError):
            self.registry.cleanup(self.old, self.new)
        self.assertEqual(self.deleted, [])

    def test_changed_latest_stops_before_next_delete(self):
        with patch.object(self.registry, "latest", side_effect=[self.new, self.new, self.old]):
            with self.assertRaises(RuntimeError):
                self.registry.cleanup(self.old, self.new)
        self.assertEqual(self.deleted, [self.old])

    def test_corrupt_child_stops_before_any_delete(self):
        self.data[self.old_proof] = b"{}"
        with self.assertRaises(ValueError):
            self.registry.cleanup(self.old, self.new)
        self.assertEqual(self.deleted, [])

    def test_unknown_media_type_stops_before_any_delete(self):
        self.latest = self.store({"mediaType": "unknown"})
        with self.assertRaises(ValueError):
            self.registry.cleanup(self.old, self.latest)
        self.assertEqual(self.deleted, [])
