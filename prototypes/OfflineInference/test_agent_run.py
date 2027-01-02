import io
import json
import tempfile
import unittest
from contextlib import nullcontext, redirect_stderr, redirect_stdout
from pathlib import Path
from unittest.mock import patch

import run
import trained_run
from test_run import archive, container


def successful_result():
    return {
        "passed": 1, "stage": 3, "error": 0,
        "agent_valid": 1, "agent_invalid": 1, "agent_malformed": 1,
        "agent_repeated": 1, "agent_missing": 1, "agent_denied": 1,
        "agent_model_requests": 8, "agent_tool_invocations": 2,
    }


def observed_failure():
    return {
        **successful_result(), "passed": 0, "stage": 17, "error": 1,
        "agent_case": 2, "agent_failure": 3, "agent_witness": 3,
        "agent_observed_cases": 6, "agent_invalid": 0, "agent_witness_case_2": 3,
        "agent_tool_invocations": 3,
    }


def agent_container():
    info = container()
    info["HostConfig"]["Memory"] = info["HostConfig"]["MemorySwap"] = 6 * 1024**3
    info["Config"]["Cmd"] = ["--agent"]
    return info


class AgentProofTests(unittest.TestCase):
    def test_complete_observations_preserve_unsupported_cases_as_failure(self):
        result = observed_failure()
        self.assertEqual(run.read_result(archive(result), True, True, agent=True), result)
        observations = {name: value for name, value in result.items() if name in run.AGENT_OBSERVATION_KEYS}
        failure = run.ProofFailure(17, 1, agent_case=2, agent_failure=3, agent_witness=3,
                                   agent_observations=observations)
        self.assertEqual(failure.report(), {**result, "cleanup_failed": 0})
        observations["agent_invalid"] = 1
        self.assertEqual(failure.report()["agent_invalid"], 0)
        for key, values in {
            "agent_observed_cases": (-1, 7, True, 2.5),
            "agent_invalid": (1, 2),
            "agent_witness_case_2": (0, 7, 8, 9, True, 3.5),
            "agent_model_requests": (5, 7, 19, True),
            "agent_tool_invocations": (1, 9, True),
            "passed": (1,), "stage": (16, 18),
        }.items():
            for value in values:
                with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                    run.read_result(archive({**result, key: value}), True, True, agent=True)
        for key in run.AGENT_OBSERVATION_BASE_KEYS | {"agent_witness_case_2"}:
            incomplete = dict(result)
            del incomplete[key]
            with self.subTest(missing=key), self.assertRaises(ValueError):
                run.read_result(archive(incomplete), True, True, agent=True)
        for offline, trained in ((False, False), (True, False), (True, True)):
            with self.subTest(offline=offline, trained=trained), self.assertRaises(ValueError):
                run.read_result(archive(result), offline, trained)

    def test_partial_observations_do_not_claim_unattempted_cases(self):
        result = {
            **observed_failure(), "agent_observed_cases": 2, "agent_model_requests": 3,
            "agent_tool_invocations": 1, "agent_malformed": 0, "agent_repeated": 0,
            "agent_missing": 0, "agent_denied": 0,
        }
        self.assertEqual(run.read_result(archive(result), True, True, agent=True), result)
        for field in ("agent_malformed", "agent_repeated", "agent_missing", "agent_denied"):
            with self.subTest(field=field), self.assertRaises(ValueError):
                run.read_result(archive({**result, field: 1}), True, True, agent=True)
        for case, witness in ((3, 1), (4, 7), (7, 7)):
            with self.subTest(case=case, witness=witness), self.assertRaises(ValueError):
                run.read_result(archive({**result, f"agent_witness_case_{case}": witness}), True, True, agent=True)
        fatal = {**result, "agent_witness_case_3": 7}
        self.assertEqual(run.read_result(archive(fatal), True, True, agent=True), fatal)
        for stage in (16, 18):
            with self.subTest(stage=stage), self.assertRaises(ValueError):
                run.ProofFailure(stage, 1, agent_case=2, agent_failure=3, agent_witness=3,
                                 agent_observations={name: value for name, value in result.items()
                                                     if name in run.AGENT_OBSERVATION_KEYS})

    def test_success_requires_all_case_witnesses_and_exact_actual_counts(self):
        self.assertEqual(run.read_result(archive(successful_result()), True, True, agent=True),
                         successful_result())
        mutations = []
        for flag in run.AGENT_SUCCESS_FLAGS:
            mutations.extend(({**successful_result(), flag: value} for value in (0, 2, True)))
            missing = successful_result()
            del missing[flag]
            mutations.append(missing)
        for key, values in {
            "agent_model_requests": (7, 9, 8.5, 19),
            "agent_tool_invocations": (0, 1, 3, 2.5),
            "stage": (1, 17), "error": (1,),
        }.items():
            mutations.extend(({**successful_result(), key: value} for value in values))
        mutations.append({**successful_result(), "provider_output": "synthetic private output"})
        mutations.append({**successful_result(), "updates": 9})
        for result in mutations:
            with self.subTest(result=result), self.assertRaises(ValueError):
                run.read_result(archive(result), True, True, agent=True)

    def test_agent_artifacts_and_failure_stages_are_not_accepted_by_other_modes(self):
        for trained in (False, True):
            with self.subTest(trained=trained), self.assertRaises(ValueError):
                run.read_result(archive(successful_result()), True, trained)
            for stage in (16, 17, 18):
                result = {"passed": 0, "stage": stage, "error": 4}
                with self.subTest(trained=trained, stage=stage), self.assertRaises(ValueError):
                    run.read_result(archive(result), True, trained)
                self.assertEqual(run.read_result(archive(result), True, True, agent=True), result)
        for stage in (13, 14, 15):
            with self.subTest(stage=stage), self.assertRaises(ValueError):
                run.read_result(archive({"passed": 0, "stage": stage, "error": 4}),
                                True, True, agent=True)

    def test_agent_command_requires_the_trained_offline_confinement(self):
        run.validate_container(agent_container(), True, True, agent=True)
        for field in ("Memory", "MemorySwap"):
            for memory in (0, 4 * 1024**3, 7 * 1024**3):
                info = agent_container()
                info["HostConfig"][field] = memory
                with self.subTest(field=field, memory=memory), self.assertRaises(ValueError):
                    run.validate_container(info, True, True, agent=True)
        for command in ("--trained", "--offline", "--positive"):
            info = agent_container()
            info["Config"]["Cmd"] = [command]
            with self.subTest(command=command), self.assertRaises(ValueError):
                run.validate_container(info, True, True, agent=True)
        with self.assertRaises(ValueError):
            run.validate_container(agent_container(), True, True)
        for offline, trained, agent in ((False, True, True), (True, False, True), (True, True, 1)):
            with self.subTest(offline=offline, trained=trained, agent=agent), \
                    patch.object(run, "require_hosted_runner"), patch.object(run, "command") as command:
                with self.assertRaises(ValueError):
                    run.run_container("synthetic-policy", offline, trained=trained, agent=agent)
                command.assert_not_called()

    def test_model_copy_and_confinement_inspection_precede_agent_start(self):
        calls = []
        identifier = "a" * 64
        model = Path("synthetic-model")

        def command(*args, **kwargs):
            calls.append(args)
            if args[1] == "create":
                return identifier.encode("ascii")
            if args[1] == "inspect":
                return json.dumps([agent_container()]).encode("ascii")
            if args[1] == "wait":
                return b"0"
            if args[1] == "cp" and args[-1] == "-":
                return archive(successful_result())
            return b""

        with patch.object(run, "require_hosted_runner"), patch.object(run, "command", side_effect=command):
            self.assertEqual(run.run_container("synthetic-policy", True, trained=True,
                                              image="synthetic-image", model_directory=model, agent=True),
                             successful_result())
        self.assertEqual(calls[0][-2:], ("synthetic-image", "--agent"))
        self.assertEqual(calls[0][calls[0].index("--memory") + 1], "6g")
        self.assertEqual(calls[0][calls[0].index("--memory-swap") + 1], "6g")
        self.assertLess(calls.index(("docker", "cp", f"{model}/.", f"{identifier}:/model")),
                        calls.index(("docker", "inspect", identifier)))
        self.assertLess(calls.index(("docker", "inspect", identifier)),
                        calls.index(("docker", "start", identifier)))
        self.assertEqual(calls[-1], ("docker", "rm", "--force", "--volumes", identifier))

    def test_native_agent_failure_stays_numeric_and_container_is_removed(self):
        for diagnostics in ({"agent_failure": 2, "agent_format": 2},
                            {"agent_failure": 3, "agent_witness": 4}, observed_failure()):
            for cleanup_failed in (False, True):
                with self.subTest(diagnostics=diagnostics, cleanup_failed=cleanup_failed):
                    failure = {"passed": 0, "stage": 17, "error": 1, "agent_case": 1, **diagnostics}
                    calls = []
                    identifier = "a" * 64

                    def command(*args, **kwargs):
                        calls.append(args)
                        if args[1] == "create":
                            return identifier.encode("ascii")
                        if args[1] == "inspect":
                            return json.dumps([agent_container()]).encode("ascii")
                        if args[1] == "wait":
                            return b"1"
                        if args[1] == "cp" and args[-1] == "-":
                            return archive(failure)
                        if args[1] == "rm" and cleanup_failed:
                            raise ValueError("Synthetic removal failure.")
                        return b""

                    with patch.object(run, "require_hosted_runner"), patch.object(run, "command", side_effect=command):
                        with self.assertRaises(run.ProofFailure) as caught:
                            run.run_container("synthetic-policy", True, trained=True,
                                              model_directory=Path("synthetic-model"), agent=True)
                    self.assertEqual(caught.exception.report(), {**failure, "cleanup_failed": int(cleanup_failed)})
                    self.assertEqual(calls[-1], ("docker", "rm", "--force", "--volumes", identifier))

    def test_failure_diagnostics_are_bounded_paired_and_agent_only(self):
        valid = {"passed": 0, "stage": 17, "error": 1, "agent_case": 1, "agent_failure": 2}
        self.assertEqual(run.read_result(archive(valid), True, True, agent=True), valid)
        for key, values in {
            "agent_case": (-1, 7, True, 1.5, "synthetic"),
            "agent_failure": (0, 9, True, 2.5, "synthetic"),
            "stage": (16, 18), "passed": (1,), "error": (0,),
        }.items():
            for value in values:
                with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                    run.read_result(archive({**valid, key: value}), True, True, agent=True)
        for key in ("agent_case", "agent_failure"):
            incomplete = dict(valid)
            del incomplete[key]
            with self.subTest(missing=key), self.assertRaises(ValueError):
                run.read_result(archive(incomplete), True, True, agent=True)
        for offline, trained in ((False, False), (True, False), (True, True)):
            with self.subTest(offline=offline, trained=trained), self.assertRaises(ValueError):
                run.read_result(archive(valid), offline, trained)
        for case, reason in ((None, 2), (1, None), (True, 2), (1, 9), (1.0, 2)):
            with self.subTest(case=case, reason=reason), self.assertRaises(ValueError):
                run.ProofFailure(17, 1, agent_case=case, agent_failure=reason)

    def test_parse_format_diagnostics_cannot_escape_the_parse_failure(self):
        valid = {"passed": 0, "stage": 17, "error": 1,
                 "agent_case": 1, "agent_failure": 2, "agent_format": 2}
        self.assertEqual(run.read_result(archive(valid), True, True, agent=True), valid)
        for key, values in {
            "agent_format": (0, 9, True, 2.5, "synthetic"),
            "agent_failure": (1, 3, 8), "stage": (16, 18), "passed": (1,),
        }.items():
            for value in values:
                with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                    run.read_result(archive({**valid, key: value}), True, True, agent=True)
        for key in ("agent_case", "agent_failure"):
            incomplete = dict(valid)
            del incomplete[key]
            with self.subTest(missing=key), self.assertRaises(ValueError):
                run.read_result(archive(incomplete), True, True, agent=True)
        for reason, category in ((None, 2), (1, 2), (2, 9), (2, True), (2, 2.0)):
            with self.subTest(reason=reason, category=category), self.assertRaises(ValueError):
                run.ProofFailure(17, 1, agent_case=1, agent_failure=reason, agent_format=category)

    def test_witness_diagnostics_cannot_escape_the_witness_failure(self):
        valid = {"passed": 0, "stage": 17, "error": 1,
                 "agent_case": 1, "agent_failure": 3, "agent_witness": 4}
        for category in range(1, 9):
            result = {**valid, "agent_witness": category}
            with self.subTest(category=category):
                self.assertEqual(run.read_result(archive(result), True, True, agent=True), result)
                self.assertEqual(run.ProofFailure(17, 1, agent_case=1, agent_failure=3,
                                                  agent_witness=category).report(),
                                 {**result, "cleanup_failed": 0})
        for key, values in {
            "agent_witness": (0, 9, True, 2.5, "synthetic"),
            "agent_failure": (1, 2, 8), "stage": (16, 18), "passed": (1,), "error": (0,),
            "agent_format": (2,),
        }.items():
            for value in values:
                with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                    run.read_result(archive({**valid, key: value}), True, True, agent=True)
        for key in ("agent_case", "agent_failure"):
            incomplete = dict(valid)
            del incomplete[key]
            with self.subTest(missing=key), self.assertRaises(ValueError):
                run.read_result(archive(incomplete), True, True, agent=True)
        for offline, trained in ((False, False), (True, False), (True, True)):
            with self.subTest(offline=offline, trained=trained), self.assertRaises(ValueError):
                run.read_result(archive(valid), offline, trained)
        for reason, category in ((None, 4), (2, 4), (3, 9), (3, True), (3, 4.0)):
            with self.subTest(reason=reason, category=category), self.assertRaises(ValueError):
                run.ProofFailure(17, 1, agent_case=1, agent_failure=reason, agent_witness=category)

    def test_agent_entrypoint_rejects_unknown_arguments_before_acquisition(self):
        for arguments in ([], ["--run", "--agent"], ["--run", "synthetic-command"]):
            output, errors = io.StringIO(), io.StringIO()
            with self.subTest(arguments=arguments), \
                    patch.object(trained_run.sys, "argv", ["agent_run.py", *arguments]), \
                    patch.object(run, "require_hosted_runner") as hosted, \
                    patch.object(trained_run, "fetch") as fetch, patch.object(run, "command") as command, \
                    redirect_stdout(output), redirect_stderr(errors):
                self.assertEqual(trained_run.entrypoint(agent=True), 1)
                self.assertEqual(json.loads(errors.getvalue()),
                                 {"passed": 0, "stage": 20, "error": 1, "cleanup_failed": 0})
                self.assertEqual(output.getvalue(), "")
                hosted.assert_not_called()
                fetch.assert_not_called()
                command.assert_not_called()

    def test_agent_orchestration_keeps_positive_control_separate_and_cleans_public_context(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory) / "OfflineInference"
            desktop = Path(directory) / "Desktop"
            root.mkdir()
            desktop.mkdir()
            for name in ("OfflineInference.csproj", "NuGet.Config", "Program.cs", "TrainedProof.cs",
                         "InitializationDiagnostics.cs", "BoundedAgentTurn.cs", "LocalAgentProof.cs",
                         "packages.lock.json", "Dockerfile.trained"):
                (root / name).write_text("synthetic build input", encoding="utf-8")
            for name in ("StreamingChatClient.cs", "FoundryLocalStreamingBackend.cs"):
                (desktop / name).write_text("synthetic build input", encoding="utf-8")
            output = io.StringIO()
            with patch.object(trained_run, "__file__", str(root / "trained_run.py")), \
                    patch.object(trained_run.sys, "argv", ["agent_run.py", "--run"]), \
                    patch.object(run, "require_hosted_runner"), \
                    patch.object(trained_run, "acquisition_deadline", return_value=nullcontext()), \
                    patch.object(trained_run, "fetch") as fetch, patch.object(run, "command") as command, \
                    patch.object(run, "run_container", side_effect=[
                        {"passed": 1, "stage": 1, "error": 0}, successful_result()]) as execute, \
                    redirect_stdout(output):
                trained_run.main(agent=True)
            self.assertEqual(fetch.call_count, len(trained_run.ASSETS))
            positive, native = execute.call_args_list
            self.assertFalse(positive.kwargs["offline"])
            self.assertNotIn("agent", positive.kwargs)
            self.assertTrue(native.kwargs["offline"] and native.kwargs["trained"] and native.kwargs["agent"])
            self.assertEqual(native.kwargs["model_directory"], root / ".proof-context" / "model")
            self.assertEqual(json.loads(output.getvalue()), successful_result())
            self.assertFalse((root / ".proof-context").exists())
            self.assertEqual(command.call_args_list[-1].args[:3], ("docker", "image", "rm"))


if __name__ == "__main__":
    unittest.main()
