import hashlib
import io
import json
import re
import tempfile
import unittest
from contextlib import nullcontext, redirect_stderr, redirect_stdout
from email.message import Message
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.response import addinfourl

import run
import trained_run
from test_run import archive, container


class TrainedProofTests(unittest.TestCase):
    def setUp(self):
        deadline = patch.object(trained_run, "acquisition_deadline", return_value=nullcontext())
        deadline.start()
        self.addCleanup(deadline.stop)

    def test_candidate_manifest_has_bounded_sha256_pins(self):
        self.assertEqual(len(trained_run.ASSETS), 7)
        for size, digest in trained_run.ASSETS.values():
            self.assertGreater(size, 0)
            self.assertIsNotNone(re.fullmatch(r"[0-9a-f]{64}", digest))

    def test_runner_guard_precedes_acquisition_and_execution(self):
        with patch.object(trained_run.sys, "argv", ["trained_run.py", "--run"]), \
                patch.object(run, "require_hosted_runner", side_effect=ValueError("synthetic")), \
                patch.object(trained_run, "fetch") as fetch, patch.object(run, "command") as command:
            with self.assertRaises(run.ProofFailure) as failure:
                trained_run.main()
            self.assertEqual((failure.exception.stage, failure.exception.error), (20, 1))
            fetch.assert_not_called()
            command.assert_not_called()

    def test_entrypoint_emits_only_fixed_stage_34_diagnostics(self):
        failure = run.ProofFailure(34, 5, container_category=3, artifact_category=2, exit_category=0)
        output, errors = io.StringIO(), io.StringIO()
        with patch.object(trained_run, "main", side_effect=failure), \
                redirect_stdout(output), redirect_stderr(errors):
            self.assertEqual(trained_run.entrypoint(), 1)
        self.assertEqual(output.getvalue(), "")
        self.assertEqual(json.loads(errors.getvalue()), failure.report())
        self.assertTrue(all(type(value) is int for value in json.loads(errors.getvalue()).values()))

    def test_only_exact_https_redirect_destinations_are_allowed(self):
        cdn = "https://us.aws.cdn.hf.co/file?signature=synthetic"
        small = (f"https://huggingface.co/api/resolve-cache/models/{trained_run.REPOSITORY}/"
                 f"{trained_run.REVISION}/LICENSE?etag=synthetic")
        self.assertTrue(trained_run.redirect_allowed("model.onnx", cdn))
        self.assertTrue(trained_run.redirect_allowed("LICENSE", small))
        for target in (
            "http://us.aws.cdn.hf.co/file?signature=synthetic",
            "https://us.aws.cdn.hf.co.evil.invalid/file?signature=synthetic",
            "https://user@us.aws.cdn.hf.co/file?signature=synthetic",
            "https://us.aws.cdn.hf.co:444/file?signature=synthetic",
            "https://us.aws.cdn.hf.co/file?signature=synthetic#fragment",
            "https://huggingface.co/api/resolve-cache/models/other/file",
        ):
            with self.subTest(target=target):
                self.assertFalse(trained_run.redirect_allowed("model.onnx", target))
                self.assertFalse(trained_run.redirect_allowed("LICENSE", target))

    def test_valid_redirect_streams_and_checks_size_and_digest(self):
        payload = b"synthetic"
        digest = hashlib.sha256(payload).hexdigest()
        target = (f"https://huggingface.co/api/resolve-cache/models/{trained_run.REPOSITORY}/"
                  f"{trained_run.REVISION}/LICENSE?etag=synthetic")
        headers = Message()
        headers["Location"] = target
        response_headers = Message()
        response_headers["Content-Length"] = str(len(payload))
        response = addinfourl(io.BytesIO(payload), response_headers, target, 200)

        class Opener:
            calls = []

            def open(self, request, timeout):
                self.calls.append(request.full_url)
                if len(self.calls) == 1:
                    raise HTTPError(request.full_url, 307, "synthetic", headers, io.BytesIO())
                return response

        opener = Opener()
        with tempfile.TemporaryDirectory() as directory, \
                patch.dict(trained_run.ASSETS, {"LICENSE": (len(payload), digest)}, clear=True), \
                patch.object(trained_run.urllib.request, "build_opener", return_value=opener):
            output = Path(directory) / "LICENSE"
            trained_run.fetch("LICENSE", output)
            self.assertEqual(output.read_bytes(), payload)
            self.assertEqual(opener.calls[-1], target)

    def test_invalid_length_or_digest_removes_partial_output(self):
        for payload, expected_size, digest in [
            (b"toolong", 3, hashlib.sha256(b"foo").hexdigest()),
            (b"ab", 3, hashlib.sha256(b"foo").hexdigest()),
            (b"bad", 3, hashlib.sha256(b"foo").hexdigest()),
        ]:
            with self.subTest(payload=payload), tempfile.TemporaryDirectory() as directory:
                response = addinfourl(io.BytesIO(payload), Message(), "https://huggingface.co", 200)

                class Opener:
                    def open(self, request, timeout):
                        return response

                with patch.dict(trained_run.ASSETS, {"LICENSE": (expected_size, digest)}, clear=True), \
                        patch.object(trained_run.urllib.request, "build_opener", return_value=Opener()):
                    output = Path(directory) / "LICENSE"
                    with self.assertRaises(ValueError):
                        trained_run.fetch("LICENSE", output)
                    self.assertFalse(output.exists())

    def test_untrusted_redirect_is_not_followed(self):
        headers = Message()
        headers["Location"] = "https://evil.invalid/secret?signature=synthetic"

        class Opener:
            calls = 0

            def open(self, request, timeout):
                self.calls += 1
                raise HTTPError(request.full_url, 302, "synthetic", headers, io.BytesIO())

        opener = Opener()
        with tempfile.TemporaryDirectory() as directory, \
                patch.object(trained_run.urllib.request, "build_opener", return_value=opener):
            with self.assertRaises(ValueError):
                trained_run.fetch("model.onnx", Path(directory) / "model.onnx")
            self.assertEqual(opener.calls, 1)

    def test_existing_destination_is_never_replaced_or_deleted(self):
        response = addinfourl(io.BytesIO(b"synthetic"), Message(), "https://huggingface.co", 200)

        class Opener:
            def open(self, request, timeout):
                return response

        with tempfile.TemporaryDirectory() as directory, \
                patch.object(trained_run.urllib.request, "build_opener", return_value=Opener()):
            output = Path(directory) / "LICENSE"
            output.write_bytes(b"existing")
            with self.assertRaises(FileExistsError):
                trained_run.fetch("LICENSE", output)
            self.assertEqual(output.read_bytes(), b"existing")

    def test_trained_container_requires_its_explicit_mode(self):
        info = container()
        info["Config"]["Cmd"] = ["--trained"]
        info["HostConfig"]["Memory"] = 4 * 1024**3
        info["HostConfig"]["MemorySwap"] = 4 * 1024**3
        run.validate_container(info, True, trained=True)
        with self.assertRaises(ValueError):
            run.validate_container(info, True)

    def test_trained_result_accepts_one_update_but_rejects_missing_terminal(self):
        result = {
            "passed": 1, "stage": 3, "error": 0, "first_token_ms": 1,
            "completion_ms": 100, "updates": 1, "terminal_results": 1,
            "peak_working_set_bytes": 100, "second_turn": 1, "busy_rejected": 1,
            "cancel_cleanup_ms": 2, "timeout_cleanup_ms": 60, "unavailable_model": 1,
            "native_cancel_won": 1, "native_cancel_cleanup_ms": 3, "native_cancel_recovery": 1,
            "native_timeout_won": 1, "native_timeout_cleanup_ms": 60, "native_timeout_recovery": 1,
            "cached_restart_resolved": 1, "cached_restart_turn": 1,
        }
        self.assertEqual(run.read_result(archive(result), True, trained=True), result)
        with self.assertRaises(ValueError):
            run.read_result(archive(result), True)
        for key in run.TRAINED_RESULT_KEYS:
            incomplete = dict(result)
            del incomplete[key]
            with self.assertRaises(ValueError):
                run.read_result(archive(incomplete), True, trained=True)
        result["terminal_results"] = 0
        with self.assertRaises(ValueError):
            run.read_result(archive(result), True, trained=True)
        result["terminal_results"] = 1
        for key in ("native_cancel_won", "native_cancel_recovery", "native_timeout_won", "native_timeout_recovery",
                    "cached_restart_resolved", "cached_restart_turn"):
            for invalid in (0, 2, 0.5, True):
                with self.subTest(key=key, invalid=invalid):
                    changed = dict(result, **{key: invalid})
                    with self.assertRaises(ValueError):
                        run.read_result(archive(changed), True, trained=True)
        for key in ("native_cancel_cleanup_ms", "native_timeout_cleanup_ms"):
            for invalid in (-1, 10000, float("nan"), float("inf"), True, "60"):
                with self.subTest(key=key, invalid=invalid):
                    changed = dict(result, **{key: invalid})
                    with self.assertRaises(ValueError):
                        run.read_result(archive(changed), True, trained=True)

    def test_trained_cancellation_failure_is_sanitized(self):
        result = {"passed": 0, "stage": 13, "error": 1, "native_cancel_won": 0}
        self.assertEqual(
            run.read_result(archive(result), True, trained=True),
            {"passed": 0, "stage": 13, "error": 1},
        )
        with self.assertRaises(ValueError):
            run.read_result(archive(result), True)

    def test_trained_timeout_failure_is_sanitized_and_not_allowed_in_synthetic_mode(self):
        result = {"passed": 0, "stage": 14, "error": 3, "native_timeout_won": 0}
        self.assertEqual(run.read_result(archive(result), True, trained=True),
                         {"passed": 0, "stage": 14, "error": 3})
        self.assertEqual(run.ProofFailure(14, 3).report(),
                         {"passed": 0, "stage": 14, "error": 3, "cleanup_failed": 0})
        for offline in (False, True):
            with self.assertRaises(ValueError):
                run.read_result(archive(result), offline)

    def test_trained_restart_failure_is_sanitized_and_not_allowed_in_synthetic_mode(self):
        result = {"passed": 0, "stage": 15, "error": 4, "cached_restart_resolved": 1}
        self.assertEqual(run.read_result(archive(result), True, trained=True),
                         {"passed": 0, "stage": 15, "error": 4})
        self.assertEqual(run.ProofFailure(15, 4).report(),
                         {"passed": 0, "stage": 15, "error": 4, "cleanup_failed": 0})
        for offline in (False, True):
            with self.assertRaises(ValueError):
                run.read_result(archive(result), offline)

    def test_candidate_files_are_copied_before_inspection_and_start(self):
        identifier = "a" * 64
        info = container()
        info["Config"]["Cmd"] = ["--trained"]
        info["HostConfig"]["Memory"] = 4 * 1024**3
        info["HostConfig"]["MemorySwap"] = 4 * 1024**3
        result = {
            "passed": 1, "stage": 3, "error": 0, "first_token_ms": 1,
            "completion_ms": 100, "updates": 1, "terminal_results": 1,
            "peak_working_set_bytes": 100, "second_turn": 1, "busy_rejected": 1,
            "cancel_cleanup_ms": 2, "timeout_cleanup_ms": 60, "unavailable_model": 1,
            "native_cancel_won": 1, "native_cancel_cleanup_ms": 3, "native_cancel_recovery": 1,
            "native_timeout_won": 1, "native_timeout_cleanup_ms": 60, "native_timeout_recovery": 1,
            "cached_restart_resolved": 1, "cached_restart_turn": 1,
        }
        import json
        with patch.object(run, "require_hosted_runner"), patch.object(run, "command", side_effect=[
            identifier.encode(), b"", json.dumps([info]).encode(), b"", b"0",
            archive(result), b"",
        ]) as command:
            self.assertEqual(run.run_container("private", True, trained=True, image="synthetic",
                                               model_directory=Path("private-model")), result)
        create = command.call_args_list[0].args
        self.assertEqual(create[create.index("--memory") + 1], "4g")
        self.assertEqual(create[create.index("--memory-swap") + 1], "4g")
        self.assertEqual(command.call_args_list[1].args[:2], ("docker", "cp"))
        self.assertEqual(command.call_args_list[2].args[:2], ("docker", "inspect"))
        self.assertEqual(command.call_args_list[3].args[:2], ("docker", "start"))


class DeadlineTests(unittest.TestCase):
    def test_deadline_interrupts_slow_read_and_removes_partial_output(self):
        state = {"handler": None}

        def set_handler(signum, handler):
            state["handler"] = handler

        fake_signal = SimpleNamespace(
            ITIMER_REAL=0, SIGALRM=1, getitimer=lambda _: (0.0, 0.0),
            getsignal=lambda _: None, signal=set_handler, setitimer=lambda *_: None,
        )

        class SlowStream(io.BytesIO):
            def read1(self, size):
                state["handler"](1, None)

        response = addinfourl(SlowStream(b"synthetic"), Message(), "https://huggingface.co", 200)

        class Opener:
            def open(self, request, timeout):
                return response

        with tempfile.TemporaryDirectory() as directory, \
                patch.object(trained_run, "signal", fake_signal), \
                patch.dict(trained_run.ASSETS, {"LICENSE": (9, "0" * 64)}, clear=True), \
                patch.object(trained_run.urllib.request, "build_opener", return_value=Opener()):
            output = Path(directory) / "LICENSE"
            with self.assertRaises(TimeoutError):
                trained_run.fetch("LICENSE", output)
            self.assertFalse(output.exists())
            self.assertIsNone(state["handler"])


class WorkflowDispatchTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        root = Path(__file__).resolve().parents[2]
        cls.workflow = (root / ".github" / "workflows" / "offline-inference-proof.yml").read_text(
            encoding="utf-8")
        jobs = cls.workflow.split("\njobs:\n", 1)[1]
        cls.synthetic, cls.trained = jobs.split("\n  trained:\n", 1)

    def test_synthetic_is_default_and_trained_requires_separate_authorization(self):
        general = self.workflow.split("      authorized:\n", 1)[1].split("      proof:\n", 1)[0]
        proof = self.workflow.split("      proof:\n", 1)[1].split("      trained_authorized:\n", 1)[0]
        authorization = self.workflow.split("      trained_authorized:\n", 1)[1].split("\npermissions:", 1)[0]
        self.assertIn("default: false", general)
        self.assertIn("default: synthetic", proof)
        self.assertIn("- synthetic", proof)
        self.assertIn("- trained", proof)
        self.assertIn("default: false", authorization)
        self.assertIn("inputs.authorized == true && inputs.proof == 'synthetic'", self.synthetic)
        self.assertIn(
            "inputs.authorized == true && inputs.proof == 'trained' && inputs.trained_authorized == true",
            self.trained)

    def test_only_manual_and_temporary_labeled_pr_triggers_are_declared(self):
        triggers = self.workflow.split("\non:\n", 1)[1].split("\npermissions:", 1)[0]
        self.assertEqual(re.findall(r"(?m)^  ([a-z_]+):", triggers), ["workflow_dispatch", "pull_request"])
        self.assertEqual(triggers.split("\n  pull_request:\n", 1)[1].strip(), "types: [labeled]")

    def test_jobs_reject_every_other_trigger_or_pr_scope(self):
        synthetic_if = re.search(r"(?m)^    if: (.+)$", self.synthetic).group(1)
        self.assertEqual(synthetic_if,
                         "${{ github.event_name == 'workflow_dispatch' && inputs.authorized == true "
                         "&& inputs.proof == 'synthetic' }}")
        trained_if = self.trained.split("    if: >-\n", 1)[1].split("    runs-on:", 1)[0]
        self.assertEqual(" ".join(trained_if.split()), " ".join("""
            ${{ (github.event_name == 'workflow_dispatch' && inputs.authorized == true &&
                 inputs.proof == 'trained' && inputs.trained_authorized == true) ||
                (github.event_name == 'pull_request' && github.event.action == 'labeled' &&
                 github.repository == 'orsetto-ai/orsetto' && github.event.pull_request.number == 93 &&
                 github.event.pull_request.base.repo.full_name == 'orsetto-ai/orsetto' &&
                 github.event.pull_request.head.repo.full_name == 'orsetto-ai/orsetto' &&
                 github.event.pull_request.head.ref == 'issue-28-streaming-inference' &&
                 github.event.label.name == 'run-trained-offline-proof') }}
            """.split()))

    def test_pr_scope_is_rechecked_case_sensitively_before_checkout(self):
        check = self.trained.split("      - name: Verify temporary PR scope", 1)[1].split(
            "      - uses: actions/checkout@", 1)[0]
        self.assertIn("if: ${{ github.event_name == 'pull_request' }}", check)
        for binding in [
            "REPOSITORY: ${{ github.repository }}",
            "BASE_REPOSITORY: ${{ github.event.pull_request.base.repo.full_name }}",
            "HEAD_REPOSITORY: ${{ github.event.pull_request.head.repo.full_name }}",
            "PR_NUMBER: ${{ github.event.pull_request.number }}",
            "HEAD_BRANCH: ${{ github.event.pull_request.head.ref }}",
            "HEAD_SHA: ${{ github.event.pull_request.head.sha }}",
            "EVENT_ACTION: ${{ github.event.action }}",
            "EVENT_LABEL: ${{ github.event.label.name }}",
        ]:
            with self.subTest(binding=binding):
                self.assertIn(binding, check)
        for condition in [
            '''[[ "$REPOSITORY" == 'orsetto-ai/orsetto' ]]''',
            '''[[ "$BASE_REPOSITORY" == 'orsetto-ai/orsetto' ]]''',
            '''[[ "$HEAD_REPOSITORY" == 'orsetto-ai/orsetto' ]]''',
            '''[[ "$PR_NUMBER" == '93' ]]''',
            '''[[ "$HEAD_BRANCH" == 'issue-28-streaming-inference' ]]''',
            '''[[ "$HEAD_SHA" =~ ^[0-9a-f]{40}$ ]]''',
            '''[[ "$EVENT_ACTION" == 'labeled' ]]''',
            '''[[ "$EVENT_LABEL" == 'run-trained-offline-proof' ]]''',
        ]:
            with self.subTest(condition=condition):
                self.assertIn(condition, check)
        self.assertNotIn("${{", check.split("        run: |", 1)[1])

    def test_trained_job_runs_tests_before_proof_with_pinned_checkout(self):
        self.assertIn("timeout-minutes: 180", self.trained)
        self.assertIn("contents: read", self.trained)
        self.assertIn("actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1", self.trained)
        self.assertIn("persist-credentials: false", self.trained)
        self.assertIn("ref: ${{ github.event.pull_request.head.sha || github.sha }}", self.trained)
        self.assertNotIn("secrets.", self.workflow)
        tests = self.trained.index("python3 -B -m unittest test_run.py test_trained_run.py")
        proof = self.trained.index("python3 -B prototypes/OfflineInference/trained_run.py --run")
        self.assertLess(tests, proof)


if __name__ == "__main__":
    unittest.main()
