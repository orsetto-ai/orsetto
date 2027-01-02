"""Separate opt-in trained-model proof; no native SDK runs on the host."""

import hashlib
import json
import os
from pathlib import Path
import shutil
import signal
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from contextlib import contextmanager

import run

REVISION = "c056eda7447d7df98eba0950ffabd1f95d7aab55"
REPOSITORY = "techierathore/Qwen2.5-0.5B-Instruct-onnx-genai"
IMAGE = f"orsetto-issue-28-trained-proof:{uuid.uuid4().hex}"
ASSETS = {
    "model.onnx": (191725, "4bab94c84fbdd6f3ef6351505aa3cad6d8011e99c5886b2e3def4ddd99f74cd3"),
    "model.onnx.data": (320970752, "049349730cf56adaf79e2444c11eddc76ac4b114b2953c3959274952a17d5b6c"),
    "tokenizer.json": (11421892, "3fd169731d2cbde95e10bf356d66d5997fd885dd8dbb6fb4684da3f23b2585d8"),
    "genai_config.json": (1581, "a023918fb6dfdf680b0267bdb4ead00083a954194d8178d8fb1af7a0d9adbe63"),
    "tokenizer_config.json": (691, "bd9df05957db8b747d5b6fae78d8a00cc1f1bebe46f7bf3d159c17e0aaf9a5b2"),
    "chat_template.jinja": (2507, "cd8e9439f0570856fd70470bf8889ebd8b5d1107207f67a5efb46e342330527f"),
    "LICENSE": (11343, "832dd9e00a68dd83b3c3fb9f5588dad7dcf337a0db50f7d9483f310cd292e92e"),
}
LFS = {"model.onnx", "model.onnx.data", "tokenizer.json"}


def redirect_allowed(name, destination):
    parts = urllib.parse.urlsplit(destination)
    if (parts.scheme != "https" or parts.username is not None or parts.password is not None
            or parts.port not in (None, 443) or parts.fragment or len(destination) > 8192):
        return False
    if name in LFS:
        return parts.hostname == "us.aws.cdn.hf.co" and bool(parts.query)
    return (parts.hostname == "huggingface.co"
            and parts.path == f"/api/resolve-cache/models/{REPOSITORY}/{REVISION}/{name}")


@contextmanager
def acquisition_deadline():
    # This entry point runs only in a dedicated Linux process, not a worker thread.
    run.require(signal.getitimer(signal.ITIMER_REAL) == (0.0, 0.0))
    previous = signal.getsignal(signal.SIGALRM)

    def expired(signum, frame):
        raise TimeoutError("Acquisition deadline exceeded.")

    signal.signal(signal.SIGALRM, expired)
    try:
        signal.setitimer(signal.ITIMER_REAL, 600)
        yield
    finally:
        signal.setitimer(signal.ITIMER_REAL, 0)
        signal.signal(signal.SIGALRM, previous)


def fetch(name, destination):
    with acquisition_deadline():
        fetch_bounded(name, destination)


def fetch_bounded(name, destination):
    run.require(name in ASSETS)
    size, digest = ASSETS[name]
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), run.RefuseRedirects())
    url = f"https://huggingface.co/{REPOSITORY}/resolve/{REVISION}/{name}"
    request = urllib.request.Request(url, headers={"Accept-Encoding": "identity"})
    started = time.monotonic()
    try:
        response = opener.open(request, timeout=30)
    except urllib.error.HTTPError as error:
        with error:
            run.require(error.code in (301, 302, 303, 307, 308))
            location = error.headers.get("Location")
            run.require(location is not None)
            target = urllib.parse.urljoin(url, location)
            run.require(redirect_allowed(name, target))
        response = opener.open(urllib.request.Request(target, headers={"Accept-Encoding": "identity"}), timeout=30)
    created = False
    try:
        with response, open(destination, "xb") as output:
            created = True
            run.require(response.status == 200 and response.headers.get("Content-Encoding", "identity") == "identity")
            declared = response.headers.get("Content-Length")
            run.require(declared is None or int(declared) == size)
            count = 0
            checksum = hashlib.sha256()
            while True:
                run.require(time.monotonic() - started < 600)
                chunk = response.read1(min(1024 * 1024, size - count + 1))
                if not chunk:
                    break
                count += len(chunk)
                run.require(count <= size)
                checksum.update(chunk)
                output.write(chunk)
            run.require(count == size and checksum.hexdigest() == digest)
            if hasattr(os, "fchmod"):
                os.fchmod(output.fileno(), 0o644)
    except Exception:
        if created:
            destination.unlink(missing_ok=True)
        raise


def main(agent=False):
    with run.phase(20):
        run.require(type(agent) is bool)
        run.require(sys.argv[1:] == ["--run"])
        run.require_hosted_runner()
        root = Path(__file__).resolve().parent
        context = root / ".proof-context"
        run.require(not context.exists())
    with run.phase(21):
        context.mkdir(mode=0o700)
    image_built = False
    try:
        with run.phase(21):
            for name in ("build", "model", "docker-config"):
                (context / name).mkdir(mode=0o755 if name == "model" else 0o700)
            build = context / "build"
            for name in ("OfflineInference", "Desktop"):
                (build / name).mkdir(mode=0o700)
            for name in ("OfflineInference.csproj", "NuGet.Config", "Program.cs",
                         "TrainedProof.cs", "InitializationDiagnostics.cs", "BoundedAgentTurn.cs",
                         "LocalAgentProof.cs", "packages.lock.json"):
                source = root / name
                run.require(source.is_file() and not source.is_symlink())
                shutil.copyfile(source, build / "OfflineInference" / name)
            for name in ("StreamingChatClient.cs", "FoundryLocalStreamingBackend.cs"):
                source = root.parent / "Desktop" / name
                run.require(source.is_file() and not source.is_symlink())
                shutil.copyfile(source, build / "Desktop" / name)
            dockerfile = root / "Dockerfile.trained"
            run.require(dockerfile.is_file() and not dockerfile.is_symlink())
            shutil.copyfile(dockerfile, build / "Dockerfile")
        with run.phase(22):
            for name in ASSETS:
                fetch(name, context / "model" / name)
            seccomp = context / "seccomp.json"
            seccomp.write_text(json.dumps(run.SECCOMP), encoding="utf-8")
        with run.phase(23):
            run.command("docker", "build", "--platform", "linux/amd64", "--tag", IMAGE, str(build))
        image_built = True
        run.run_container(seccomp, offline=False, trained=True, image=IMAGE)
        result = run.run_container(seccomp, offline=True, trained=True, image=IMAGE,
                                   model_directory=context / "model", agent=agent)
    finally:
        try:
            run.cleanup(lambda: shutil.rmtree(context), 40)
        finally:
            if image_built:
                run.cleanup(lambda: run.command("docker", "image", "rm", IMAGE, timeout=30), 41)
    print(json.dumps(result, sort_keys=True))


def entrypoint(agent=False):
    try:
        main(agent=agent)
        return 0
    except run.ProofFailure as failure:
        print(json.dumps(failure.report(), sort_keys=True), file=sys.stderr)
        return 1
    except Exception:
        print(json.dumps(run.ProofFailure(20, 4).report(), sort_keys=True), file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(entrypoint())
