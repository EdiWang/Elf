"""Remove only manifests superseded by this Docker Hub release."""

import base64
import hashlib
import http.client
import json
import os
import re
import sys


INDEXES = {
    "application/vnd.oci.image.index.v1+json",
    "application/vnd.docker.distribution.manifest.list.v2+json",
}
IMAGES = {
    "application/vnd.oci.image.manifest.v1+json",
    "application/vnd.docker.distribution.manifest.v2+json",
}
ACCEPT = ", ".join(sorted(INDEXES | IMAGES))


def digest(value):
    if not re.fullmatch(r"sha256:[0-9a-f]{64}", value or ""):
        raise ValueError("Missing or invalid manifest digest")
    return value


def request(host, method, path, authorization):
    connection = http.client.HTTPSConnection(host, timeout=30)
    try:
        connection.request(method, path, headers={"Authorization": authorization, "Accept": ACCEPT})
        response = connection.getresponse()
        return response.status, response.headers, response.read()
    finally:
        connection.close()


class Registry:
    def __init__(self, image, password, scope):
        if not re.fullmatch(r"[a-z0-9_-]+/elf", image):
            raise ValueError("Unexpected Docker Hub repository")
        self.image = image
        username = image.split("/")[0]
        basic = base64.b64encode(f"{username}:{password}".encode()).decode()
        status, _, body = request(
            "auth.docker.io", "GET",
            f"/token?service=registry.docker.io&scope=repository:{image}:{scope}",
            f"Basic {basic}",
        )
        if status != 200:
            raise RuntimeError(f"Docker Hub authentication failed (HTTP {status})")
        self.authorization = "Bearer " + json.loads(body)["token"]

    def call(self, method, path):
        status, headers, data = request(
            "registry-1.docker.io", method, f"/v2/{self.image}/{path}", self.authorization
        )
        if status == 404 and method in ("HEAD", "DELETE"):
            return None, None
        if status != (202 if method == "DELETE" else 200):
            raise RuntimeError(f"{method} {path} failed (HTTP {status})")
        return headers, data

    def latest(self):
        headers, _ = self.call("HEAD", "manifests/latest")
        return "none" if headers is None else digest(headers.get("Docker-Content-Digest"))

    def manifests(self, root, *, protect_subjects=False):
        # Reverse postorder keeps parents before children, even for shared sub-indexes.
        ordered = {}

        def visit(ref):
            if ref in ordered:
                return
            _, data = self.call("GET", f"manifests/{digest(ref)}")
            if "sha256:" + hashlib.sha256(data).hexdigest() != ref:
                raise ValueError("Registry manifest digest mismatch")
            manifest = json.loads(data)
            # A subject may be referenced by an artifact without belonging to that release.
            if protect_subjects and "subject" in manifest:
                visit(manifest["subject"]["digest"])
            if manifest["mediaType"] in INDEXES and manifest["manifests"]:
                for child in manifest["manifests"]:
                    visit(child["digest"])
            elif manifest["mediaType"] not in IMAGES:
                raise ValueError("Unknown manifest type or empty index")
            ordered[ref] = None

        visit(root)
        return list(reversed(ordered))

    def verify(self, published):
        headers, data = self.call("GET", "tags/list")
        if headers.get("Link") or json.loads(data)["tags"] != ["latest"]:
            raise RuntimeError("Unexpected Docker Hub tags, refusing cleanup")
        if self.latest() != published:
            raise RuntimeError("Remote latest does not match this build")

    def cleanup(self, previous, published):
        self.verify(digest(published))
        if previous == "none" or previous == published:
            return
        protected = set(self.manifests(published, protect_subjects=True))
        for ref in self.manifests(previous):
            if ref not in protected:
                self.verify(published)
                print(f"Removing superseded manifest {ref}")
                self.call("DELETE", f"manifests/{ref}")
        self.verify(published)


if __name__ == "__main__":
    mode = sys.argv[1]
    if mode not in ("snapshot", "cleanup"):
        raise ValueError("Expected snapshot or cleanup")
    registry = Registry(
        os.environ["IMAGE"], os.environ["DOCKER_HUB_ACCESS_TOKEN"],
        "pull" if mode == "snapshot" else "pull,push,delete",
    )
    if mode == "snapshot":
        previous = registry.latest()
        print(f"Previous latest: {previous}")
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
            print(f"digest={previous}", file=output)
    else:
        registry.cleanup(os.environ["PREVIOUS_DIGEST"], os.environ["PUBLISHED_DIGEST"])
