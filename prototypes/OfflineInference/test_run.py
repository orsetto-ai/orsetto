import io
import json
import tarfile
import unittest
from copy import deepcopy
from contextlib import redirect_stderr, redirect_stdout
from email.message import Message
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.response import addinfourl

import run


def container(offline=True):
    return {
        "HostConfig": {
            "Memory": 2 * 1024**3, "MemorySwap": 2 * 1024**3,
            "NetworkMode": "none", "LogConfig": {"Type": "none"},
            "Dns": ["127.0.0.1"],
            "Privileged": False, "ReadonlyRootfs": False, "CapDrop": ["ALL"],
            "IpcMode": "private", "CgroupnsMode": "private",
            "SecurityOpt": ["no-new-privileges"] + (["seccomp=private"] if offline else []),
        },
        "Config": {
            "User": "1654:1654", "Hostname": "orsetto-offline-proof",
            "Env": ["HOME=/state", "DOTNET_EnableDiagnostics=0",
                                      "ORSETTO_OFFLINE_PROOF=1"],
            "Entrypoint": ["dotnet", "/app/OfflineInference.dll"],
            "Cmd": ["--offline" if offline else "--positive"],
        },
        "Mounts": [],
    }


def archive(result, symlink=False):
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode="w") as bundle:
        entry = tarfile.TarInfo("result.json")
        data = json.dumps(result).encode()
        if symlink:
            entry.type = tarfile.SYMTYPE
            entry.linkname = "private"
        else:
            entry.size = len(data)
        bundle.addfile(entry, io.BytesIO(data))
    return buffer.getvalue()


class ProofTests(unittest.TestCase):
    def test_invalid_natural_stop_reference_blocks_all_acquisition_and_execution(self):
        with patch.object(run.sys, "argv", ["run.py", "--run"]), \
                patch.object(run, "require_natural_stop_fixture",
                             side_effect=ValueError("Invalid natural-stop fixture.")), \
                patch.object(run, "fetch") as fetch, patch.object(run, "command") as command:
            with self.assertRaises(run.ProofFailure) as failure:
                run.main()
            self.assertEqual((failure.exception.stage, failure.exception.error), (20, 1))
            fetch.assert_not_called()
            command.assert_not_called()

    def test_contributor_and_self_hosted_execution_are_rejected_before_acquisition(self):
        for platform, environment in [
            ("win32", {"GITHUB_ACTIONS": "true", "RUNNER_ENVIRONMENT": "github-hosted"}),
            ("linux", {}),
            ("linux", {"GITHUB_ACTIONS": "true", "RUNNER_ENVIRONMENT": "self-hosted"}),
        ]:
            with self.subTest(platform=platform, environment=environment), \
                    patch.object(run.sys, "argv", ["run.py", "--run"]), \
                    patch.object(run.sys, "platform", platform), \
                    patch.dict(run.os.environ, environment, clear=True), \
                    patch.object(run, "fetch") as fetch, patch.object(run, "command") as command:
                with self.assertRaises(ValueError):
                    run.main()
                fetch.assert_not_called()
                command.assert_not_called()

    def test_direct_container_calls_reject_undeclared_or_self_hosted_execution(self):
        for platform, environment in [
            ("win32", {"GITHUB_ACTIONS": "true", "RUNNER_ENVIRONMENT": "github-hosted"}),
            ("linux", {}),
            ("linux", {"GITHUB_ACTIONS": "true", "RUNNER_ENVIRONMENT": "self-hosted"}),
        ]:
            for offline in (False, True):
                with self.subTest(platform=platform, environment=environment, offline=offline), \
                        patch.object(run.sys, "platform", platform), \
                        patch.dict(run.os.environ, environment, clear=True), \
                        patch.object(run, "command") as command:
                    with self.assertRaises(ValueError):
                        run.run_container("synthetic", offline)
                    command.assert_not_called()

    def test_declared_hosted_runner_reaches_only_the_mocked_container_command(self):
        for offline in (False, True):
            with self.subTest(offline=offline), \
                    patch.object(run, "command", side_effect=ValueError("synthetic")) as command, \
                    patch.object(run.sys, "platform", "linux"), \
                    patch.dict(run.os.environ, {"GITHUB_ACTIONS": "true",
                                                "RUNNER_ENVIRONMENT": "github-hosted"}, clear=True):
                with self.assertRaises(run.ProofFailure) as failure:
                    run.run_container("synthetic", offline)
                self.assertEqual(failure.exception.stage, 30)
                self.assertEqual(command.call_count, 1)

    def test_original_eos_and_old_second_prompt_cannot_pass(self):
        for prompt, eos in [(run.FIRST_PROMPT, 1),
                            (run.FIRST_PROMPT + run.FIRST_TEXT + "[user]Again.[assistant]", 15)]:
            with self.subTest(prompt=prompt, eos=eos):
                with self.assertRaisesRegex(ValueError, "natural-stop fixture"):
                    run.reference(prompt, eos=eos)

    def test_disclosed_turns_stop_before_budget_without_visible_eos(self):
        self.assertEqual(run.reference(run.FIRST_PROMPT), '.Fvwy}&6V7X;`K!')
        self.assertEqual(run.reference(run.SECOND_PROMPT), 'BngY=dS1L#0J~(:^Gx{".Fvwy}&6V7X;`K!')
        with self.assertRaises(ValueError):
            run.reference(run.FIRST_PROMPT, budget=15)
        with self.assertRaises(ValueError):
            run.reference(run.SECOND_PROMPT, budget=35)
        self.assertNotIn(",", run.reference(run.FIRST_PROMPT))
        self.assertNotIn(",", run.reference(run.SECOND_PROMPT))
        run.require_natural_stop_fixture()

    def test_derivation_changes_only_disclosed_metadata_not_graph_or_vocabulary(self):
        config = {"model": {"eos_token_id": 1, "vocab_size": 99}, "search": {"do_sample": False}}
        tokenizer = {"model": {"vocab": {",": 15, "A": 36}},
                     "added_tokens": [{"id": 0}, {"id": 1}, {"id": 2}]}
        settings = {"eos_token": "\ue001", "chat_template": "synthetic-template"}
        original = {name: json.dumps(value).encode() for name, value in [
            ("genai_config.json", config), ("tokenizer.json", tokenizer),
            ("tokenizer_config.json", settings),
        ]}
        original["decoder.onnx"] = b"synthetic unchanged graph"
        before = dict(original)
        derived = run.derive_assets(original)
        self.assertEqual(original, before)
        self.assertIs(derived["decoder.onnx"], original["decoder.onnx"])
        expected = deepcopy(config)
        expected["model"]["eos_token_id"] = 15
        self.assertEqual(json.loads(derived["genai_config.json"]), expected)
        expected_settings = deepcopy(settings)
        expected_settings["eos_token"] = ","
        self.assertEqual(json.loads(derived["tokenizer_config.json"]), expected_settings)
        modified = json.loads(derived["tokenizer.json"])
        self.assertEqual(modified["model"], tokenizer["model"])
        self.assertEqual(modified["added_tokens"][:-1], tokenizer["added_tokens"])
        self.assertEqual(modified["added_tokens"][-1], {
            "id": 15, "content": ",", "single_word": False, "lstrip": False,
            "rstrip": False, "normalized": False, "special": True,
        })
        self.assertEqual(run.derive_assets(original), derived)
        with self.assertRaises(ValueError):
            run.validate_derived_assets(derived)
        config["model"]["eos_token_id"] = 2
        original["genai_config.json"] = json.dumps(config).encode()
        with self.assertRaises(ValueError):
            run.derive_assets(original)

    def test_container_rejects_host_access_or_egress(self):
        run.validate_container(container(), True)
        for section, key, value in [
            ("HostConfig", "Memory", 0),
            ("HostConfig", "MemorySwap", 0),
            ("HostConfig", "NetworkMode", "host"),
            ("HostConfig", "Binds", ["private:/private"]),
            ("HostConfig", "Privileged", True),
            ("HostConfig", "CapAdd", ["SYS_ADMIN"]),
            ("HostConfig", "PidMode", "host"),
            ("HostConfig", "LogConfig", {"Type": "syslog"}),
            ("HostConfig", "SecurityOpt", ["no-new-privileges"]),
            ("HostConfig", "Dns", ["192.0.2.1"]),
            ("Config", "Env", ["GITHUB_TOKEN=synthetic"]),
        ]:
            with self.subTest(key=key):
                changed = deepcopy(container())
                changed[section][key] = value
                with self.assertRaises((ValueError, KeyError)):
                    run.validate_container(changed, True)

    def test_artifact_rejects_text_and_links(self):
        self.assertEqual(run.read_result(archive({"passed": 1, "stage": 1, "error": 0}), False)["passed"], 1)
        for result, link in [
            ({"passed": 1, "stage": 1, "prompt": "synthetic"}, False),
            ({"passed": 1, "stage": 1, "updates": float("nan")}, False),
            ({"passed": 0, "stage": 1}, False),
            ({"passed": 1, "stage": 1}, True),
        ]:
            with self.subTest(result=result, link=link):
                with self.assertRaises(ValueError):
                    run.read_result(archive(result, link), False)

    def test_redirect_is_refused_before_any_request_to_destination(self):
        class SyntheticHttps(run.urllib.request.HTTPSHandler):
            def __init__(self):
                super().__init__()
                self.urls = []

            def https_open(self, request):
                self.urls.append(request.full_url)
                headers = Message()
                headers["Location"] = "https://untrusted.invalid/redirect"
                redirected = request.full_url == headers["Location"]
                response = addinfourl(io.BytesIO(b"synthetic"), headers, request.full_url,
                                      200 if redirected else 302)
                response.msg = "OK" if redirected else "Found"
                return response

        transport = SyntheticHttps()
        builder = run.urllib.request.build_opener
        handlers = []

        def build(*supplied):
            handlers.extend(supplied)
            return builder(*supplied, transport)

        with patch.object(run.urllib.request, "build_opener", side_effect=build):
            with self.assertRaises(HTTPError) as failure:
                run.fetch("synthetic.json", 9, "0" * 40)
        self.assertEqual(failure.exception.code, 302)
        self.assertEqual(transport.urls, [
            f"https://raw.githubusercontent.com/microsoft/Foundry-Local/{run.COMMIT}/synthetic.json"])
        self.assertEqual(next(item for item in handlers
                              if isinstance(item, run.urllib.request.ProxyHandler)).proxies, {})

    def test_failed_container_artifact_preserves_native_stage_before_exit_check(self):
        identifier = "a" * 64
        with patch.object(run, "require_hosted_runner"), patch.object(run, "command", side_effect=[
            identifier.encode(), json.dumps([container()]).encode(), b"", b"1",
            archive({"passed": 0, "stage": 5, "error": 4, "updates": 2}), b"",
        ]) as command:
            with self.assertRaises(run.ProofFailure) as failure:
                run.run_container("private", True)
        self.assertEqual(failure.exception.report(),
                         {"passed": 0, "stage": 5, "error": 4, "cleanup_failed": 0})
        self.assertTrue(any(call.args[:2] == ("docker", "cp") for call in command.call_args_list))
        self.assertEqual(command.call_args_list[-1].args[:3], ("docker", "rm", "--force"))

    def test_failure_artifact_rejects_unknown_codes_and_sensitive_fields(self):
        for result in [
            {"passed": 0, "stage": 99, "error": 4},
            {"passed": 0, "stage": 5, "error": 99},
            {"passed": 0, "stage": 5, "error": "synthetic secret"},
            {"passed": 0, "stage": 5, "error": 4, "sdk_log": "synthetic secret"},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": 9},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": -1},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": 1.0},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": True},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": "synthetic secret"},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": {"path": "synthetic"}},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_code": 3},
            {"passed": 0, "stage": 5, "error": 4, "managed_error_category": 1},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": 1, "managed_error_category": 1},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": 0, "managed_error_category": 5},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": 0, "managed_error_category": -1},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": 0, "managed_error_category": 1.0},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": 0, "managed_error_category": True},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": 0, "managed_error_category": None},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": 0,
             "managed_error_category": "synthetic secret"},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": 0,
             "managed_error_category": {"path": "synthetic"}},
            {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": 0,
             "exception_type": "synthetic secret"},
            {"passed": 0, "stage": 6, "error": 4, "sdk_error_category": 3},
            {"passed": 0, "stage": 5, "error": 1, "sdk_error_category": 3},
            {"passed": 1, "stage": 3, "error": 0, "sdk_error_category": 3},
        ]:
            with self.subTest(result=result):
                with self.assertRaises(ValueError):
                    run.read_result(archive(result), True)

    def test_initialization_categories_are_allowlisted_and_preserved(self):
        for category in range(9):
            artifact = {"passed": 0, "stage": 5, "error": 4, "sdk_error_category": category}
            with self.subTest(category=category):
                result = run.read_result(archive(artifact), True)
                self.assertEqual(result, artifact)
                self.assertEqual(run.ProofFailure(5, 4, result["sdk_error_category"]).report(),
                                 {**artifact, "cleanup_failed": 0})

    def test_failure_report_rejects_invalid_initialization_categories(self):
        for stage, error, category in [(5, 4, 9), (5, 4, True), (5, 4, 1.0),
                                       (6, 4, 1), (5, 1, 1)]:
            with self.subTest(stage=stage, error=error, category=category):
                with self.assertRaises(ValueError):
                    run.ProofFailure(stage, error, category)

    def test_managed_categories_are_allowlisted_and_preserved(self):
        for category in range(5):
            artifact = {"passed": 0, "stage": 5, "error": 4,
                        "sdk_error_category": 0, "managed_error_category": category}
            with self.subTest(category=category):
                result = run.read_result(archive(artifact), True)
                self.assertEqual(result, artifact)
                self.assertEqual(run.ProofFailure(5, 4, 0, category).report(),
                                 {**artifact, "cleanup_failed": 0})

    def test_failure_report_rejects_invalid_managed_categories(self):
        for sdk, category in [(None, 1), (1, 1), (0, 5), (0, True), (0, 1.0)]:
            with self.subTest(sdk=sdk, category=category):
                with self.assertRaises(ValueError):
                    run.ProofFailure(5, 4, sdk, category)

    def test_initialization_category_survives_cleanup_failure(self):
        primary = run.ProofFailure(5, 4, 0, 1)
        with self.assertRaises(run.ProofFailure) as failure:
            try:
                raise primary
            finally:
                def fail_cleanup():
                    raise OSError("synthetic secret")
                run.cleanup(fail_cleanup, 36)
        self.assertIs(failure.exception, primary)
        self.assertEqual(primary.report(),
                         {"passed": 0, "stage": 5, "error": 4,
                          "sdk_error_category": 0, "managed_error_category": 1, "cleanup_failed": 1})
        self.assertNotIn("synthetic secret", str(primary))

    def test_positive_control_rejects_initialization_category(self):
        with self.assertRaises(ValueError):
            run.read_result(archive({"passed": 0, "stage": 1, "error": 4,
                                     "sdk_error_category": 0}), False)

    def test_missing_failure_artifact_and_inconsistent_exit_are_not_success(self):
        identifier = "a" * 64
        for artifact, offline, stage, error in [
            (b"not a tar: synthetic secret", True, 34, 5),
            (archive({"passed": 1, "stage": 1, "error": 0}), False, 35, 6),
        ]:
            with self.subTest(stage=stage), patch.object(run, "require_hosted_runner"), \
                    patch.object(run, "command", side_effect=[
                identifier.encode(), json.dumps([container(offline)]).encode(),
                b"", b"1", artifact, b"",
            ]):
                with self.assertRaises(run.ProofFailure) as failure:
                    run.run_container("private", offline)
                self.assertEqual((failure.exception.stage, failure.exception.error), (stage, error))

    def test_artifact_failure_reports_only_fixed_mode_failure_and_exit_categories(self):
        identifier = "a" * 64
        secret = "synthetic model output, credentials and private path"
        modes = [(False, False, 1), (False, True, 1), (True, False, 2), (True, True, 3)]
        statuses = [(b"0", 1), (b"7", 2), (b"137", 3), (secret.encode(), 0)]
        for offline, trained, mode_category in modes:
            for operation, artifact_category in [("copy", 1), ("invalid", 2)]:
                for status, exit_category in statuses:
                    with self.subTest(offline=offline, trained=trained, operation=operation, status=status):
                        info = container(offline)
                        if offline and trained:
                            info["Config"]["Cmd"] = ["--trained"]
                            info["HostConfig"]["Memory"] = 4 * 1024**3
                            info["HostConfig"]["MemorySwap"] = 4 * 1024**3
                        artifact = (run.subprocess.CalledProcessError(
                            1, [secret], output=secret, stderr=secret)
                            if operation == "copy" else secret.encode())
                        commands = [identifier.encode()]
                        if offline and trained:
                            commands.append(b"")
                        commands.extend([json.dumps([info]).encode(), b"", status, artifact])
                        if offline and trained and operation == "copy":
                            commands.append(b"false")
                        commands.append(b"")
                        with patch.object(run, "require_hosted_runner"), \
                                patch.object(run, "command", side_effect=commands) as command:
                            with self.assertRaises(run.ProofFailure) as failure:
                                run.run_container("private", offline, trained=trained,
                                                  model_directory="model" if offline and trained else None)
                        expected = {
                            "passed": 0, "stage": 34, "error": 5, "cleanup_failed": 0,
                            "container_category": mode_category, "artifact_category": artifact_category,
                            "exit_category": exit_category,
                        }
                        if offline and trained and operation == "copy":
                            expected.update(oom_category=2, exit_detail=run.classify_exit_detail(status))
                        self.assertEqual(failure.exception.report(), expected)
                        self.assertNotIn(secret, str(failure.exception.report()))
                        self.assertEqual(command.call_args_list[-1].args[:3], ("docker", "rm", "--force"))

    def test_exit_categories_are_bounded_and_do_not_export_raw_values(self):
        for status, expected in [(b"0", 1), (b"1", 2), (b"127", 2), (b"128", 3),
                                 (b"137", 3), (b"255", 3), (b"256", 0), (b"01", 0),
                                 (b"-9", 0), (b"", 0), (b"synthetic secret", 0),
                                 ("137", 0), (None, 0), (True, 0)]:
            with self.subTest(status=status):
                self.assertEqual(run.classify_exit(status), expected)

    def test_trained_copy_failure_reports_only_fixed_oom_and_exit_details(self):
        secret = "synthetic secret"
        for status, detail in [(b"", 0), (b"0", 1), (b"137", 2), (b"139", 3),
                               (b"143", 4), (b"1", 5)]:
            for output, oom in [(b"true\n", 1), (b"false\n", 2), (secret.encode(), 0),
                                (OSError(secret), 0)]:
                with self.subTest(status=status, output=output), \
                        patch.object(run, "command", side_effect=[OSError(secret), output]) as command:
                    with self.assertRaises(run.ProofFailure) as failure:
                        run.read_container_result("a" * 64, status, True, True)
                    result = failure.exception.report()
                    self.assertEqual((result["oom_category"], result["exit_detail"]), (oom, detail))
                    self.assertEqual(result["artifact_category"], 1)
                    self.assertNotIn(secret, str(result))
                    self.assertEqual(command.call_args_list[1].args[0:4],
                                     ("docker", "inspect", "--format", "{{json .State.OOMKilled}}"))

    def test_oom_diagnostics_reject_partial_or_misplaced_categories(self):
        for values in [
            {"oom_category": 1}, {"exit_detail": 1},
            {"oom_category": True, "exit_detail": 1}, {"oom_category": 3, "exit_detail": 1},
            {"oom_category": 1, "exit_detail": 6},
        ]:
            with self.subTest(values=values), self.assertRaises(ValueError):
                run.ProofFailure(34, 5, container_category=3, artifact_category=1, exit_category=3, **values)
        with self.assertRaises(ValueError):
            run.ProofFailure(34, 5, container_category=3, artifact_category=2, exit_category=3,
                             oom_category=1, exit_detail=2)

    def test_artifact_with_sensitive_field_is_rejected_without_exporting_it(self):
        secret = "synthetic secret"
        result = archive({"passed": 0, "stage": 5, "error": 4, "sdk_log": secret})
        with patch.object(run, "command", return_value=result):
            with self.assertRaises(run.ProofFailure) as failure:
                run.read_container_result("a" * 64, b"0", True, True)
        self.assertEqual(failure.exception.report(), {
            "passed": 0, "stage": 34, "error": 5, "cleanup_failed": 0,
            "container_category": 3, "artifact_category": 2, "exit_category": 1,
        })
        self.assertNotIn(secret, str(failure.exception.report()))

    def test_entrypoint_emits_only_fixed_stage_34_diagnostics(self):
        failure = run.ProofFailure(34, 5, container_category=3, artifact_category=1, exit_category=3)
        output, errors = io.StringIO(), io.StringIO()
        with patch.object(run, "main", side_effect=failure), \
                redirect_stdout(output), redirect_stderr(errors):
            self.assertEqual(run.entrypoint(), 1)
        self.assertEqual(output.getvalue(), "")
        self.assertEqual(json.loads(errors.getvalue()), failure.report())
        self.assertTrue(all(type(value) is int for value in json.loads(errors.getvalue()).values()))

    def test_stage_34_diagnostics_survive_cleanup_failure(self):
        identifier = "a" * 64
        secret = "synthetic secret"
        with patch.object(run, "require_hosted_runner"), patch.object(run, "command", side_effect=[
            identifier.encode(), json.dumps([container(False)]).encode(), b"", b"137",
            run.subprocess.CalledProcessError(1, [secret], stderr=secret),
            OSError(secret),
        ]):
            with self.assertRaises(run.ProofFailure) as failure:
                run.run_container("private", False)
        self.assertEqual(failure.exception.report(), {
            "passed": 0, "stage": 34, "error": 5, "cleanup_failed": 1,
            "container_category": 1, "artifact_category": 1, "exit_category": 3,
        })
        self.assertNotIn(secret, str(failure.exception.report()))

    def test_stage_34_diagnostics_reject_partial_out_of_range_and_misplaced_categories(self):
        for stage, error, container_category, artifact_category, exit_category in [
            (34, 5, 1, 1, None), (34, 5, 0, 1, 1), (34, 5, 4, 1, 1),
            (34, 5, True, 1, 1), (34, 5, 1, 3, 1), (34, 5, 1, 1, 4),
            (34, 5, 1, 1, False), (35, 5, 1, 1, 1), (34, 4, 1, 1, 1),
        ]:
            with self.subTest(stage=stage, error=error, container_category=container_category,
                              artifact_category=artifact_category, exit_category=exit_category):
                with self.assertRaises(ValueError):
                    run.ProofFailure(stage, error, container_category=container_category,
                                     artifact_category=artifact_category, exit_category=exit_category)

    def test_cleanup_failure_preserves_primary_failure_without_payload(self):
        identifier = "a" * 64
        payload = "synthetic model text, SDK log, credential, private path"
        with patch.object(run, "require_hosted_runner"), patch.object(run, "command", side_effect=[
            identifier.encode(), json.dumps([container()]).encode(), b"", b"1",
            archive({"passed": 0, "stage": 7, "error": 4}),
            run.subprocess.CalledProcessError(1, [payload], stderr=payload),
        ]):
            with self.assertRaises(run.ProofFailure) as failure:
                run.run_container("private", True)
        self.assertEqual(failure.exception.report(),
                         {"passed": 0, "stage": 7, "error": 4, "cleanup_failed": 1})
        self.assertNotIn(payload, str(failure.exception))

    def test_main_never_reports_success_when_context_or_image_cleanup_fails(self):
        for stage in (40, 41):
            payload = "synthetic private path and credential"
            with self.subTest(stage=stage), \
                    patch.object(run.sys, "argv", ["run.py", "--run"]), \
                    patch.object(run.sys, "platform", "linux"), \
                    patch.dict(run.os.environ, {"GITHUB_ACTIONS": "true",
                                                "RUNNER_ENVIRONMENT": "github-hosted"}, clear=True), \
                    patch.object(run.Path, "exists", return_value=False), \
                    patch.object(run.Path, "mkdir"), \
                    patch.object(run.Path, "write_bytes"), \
                    patch.object(run.Path, "write_text"), \
                    patch.object(run.shutil, "copyfile"), \
                    patch.object(run.shutil, "rmtree",
                                 side_effect=OSError(payload) if stage == 40 else None), \
                    patch.object(run, "fetch", return_value=b"synthetic"), \
                    patch.object(run, "derive_assets", return_value={}), \
                    patch.object(run, "validate_derived_assets"), \
                    patch.object(run, "prove", return_value={"passed": 1}), \
                    patch.object(run, "command", side_effect=[
                        b"", OSError(payload) if stage == 41 else b"",
                    ]) as command:
                output, errors = io.StringIO(), io.StringIO()
                with redirect_stdout(output), redirect_stderr(errors):
                    self.assertEqual(run.entrypoint(), 1)
                self.assertEqual(output.getvalue(), "")
                self.assertEqual(json.loads(errors.getvalue()),
                                 {"passed": 0, "stage": stage, "error": 7, "cleanup_failed": 0})
                self.assertNotIn(payload, errors.getvalue())
                self.assertEqual(command.call_args_list[-1].args[:3], ("docker", "image", "rm"))

    def test_failure_reporting_never_exports_exception_or_subprocess_payload(self):
        payload = "synthetic model text, SDK log, credential, private path"
        for exception, category in [
            (ValueError(payload), 1),
            (run.subprocess.TimeoutExpired(payload, 120, output=payload, stderr=payload), 3),
            (run.subprocess.CalledProcessError(1, [payload], output=payload, stderr=payload), 4),
        ]:
            def failed_main():
                with run.phase(23):
                    raise exception

            with self.subTest(category=category), patch.object(run, "main", side_effect=failed_main):
                output = io.StringIO()
                with redirect_stderr(output):
                    self.assertEqual(run.entrypoint(), 1)
                self.assertEqual(json.loads(output.getvalue()),
                                 {"passed": 0, "stage": 23, "error": category, "cleanup_failed": 0})
                self.assertNotIn(payload, output.getvalue())

    def test_unclassified_exception_reports_only_fixed_fallback_codes(self):
        payload = "synthetic credential and SDK payload"
        with patch.object(run, "main", side_effect=RuntimeError(payload)):
            output = io.StringIO()
            with redirect_stderr(output):
                self.assertEqual(run.entrypoint(), 1)
        self.assertEqual(json.loads(output.getvalue()),
                         {"passed": 0, "stage": 20, "error": 4, "cleanup_failed": 0})
        self.assertNotIn(payload, output.getvalue())

    def test_modified_fixture_is_rejected(self):
        with self.assertRaises(ValueError):
            run.verify_blob(b"synthetic", 9, "0" * 40)

    def test_failed_inspection_never_starts_container(self):
        identifier = "a" * 64
        with patch.object(run, "require_hosted_runner"), patch.object(run, "command") as command:
            info = container()
            info["HostConfig"]["NetworkMode"] = "host"
            command.side_effect = [identifier.encode(), json.dumps([info]).encode(), b""]
            with self.assertRaises(ValueError):
                run.run_container("private", True)
            self.assertFalse(any(call.args[:2] == ("docker", "start") for call in command.call_args_list))
            self.assertEqual(command.call_args_list[-1].args[:3], ("docker", "rm", "--force"))

    def test_failed_positive_control_never_starts_native_container(self):
        with patch.object(run, "run_container", side_effect=ValueError("Synthetic failure.")) as launch:
            with self.assertRaises(ValueError):
                run.prove("private")
            self.assertEqual(launch.call_count, 1)
            self.assertFalse(launch.call_args.kwargs["offline"])

    def test_seccomp_closes_socket_and_async_bypass_paths(self):
        rules = run.SECCOMP["syscalls"]
        socket_rule = next(rule for rule in rules if "socket" in rule["names"])
        self.assertEqual(socket_rule["args"], [{"index": 0, "value": 1, "op": "SCMP_CMP_NE"}])
        blocked = {name for rule in rules for name in rule["names"]}
        self.assertTrue({"socketpair", "setns", "unshare", "clone3", "io_uring_setup"} <= blocked)


if __name__ == "__main__":
    unittest.main()
