"""Explicit GitHub-hosted Linux proof; never initializes Foundry on the host."""

import hashlib
from contextlib import contextmanager
import io
import json
import math
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import urllib.request

COMMIT = "b67031d25e6abce0ce1b333a3d656eca06a745b5"
FIXTURE = "sdk_v2/cpp/test/testdata/tiny-paged-attention"
# Git object identities from the immutable upstream commit, not a moving tag.
ASSETS = {
    "decoder.onnx": (5175, "8a29c990a3da1f89d23c0c2fd56eac53c49aac5c"),
    "genai_config.json": (1365, "f259b046ed86cbffadc0ccace94749d369e78b39"),
    "tokenizer.json": (2699, "148ec469700ed5b43eec29c04a1c4cae523165f9"),
    "tokenizer_config.json": (357, "2c0a3bdbd2d1eee94399141fbe7d3886fafd72b1"),
}
EOS_TOKEN = 15
OUTPUT_BUDGET = 40
FIRST_PROMPT = "[user]Fixed prompt.[assistant]"
FIRST_TEXT = '.Fvwy}&6V7X;`K!'
SECOND_PROMPT = FIRST_PROMPT + FIRST_TEXT + "[user]Continue.[assistant]"
SECOND_TEXT = 'BngY=dS1L#0J~(:^Gx{".Fvwy}&6V7X;`K!'
DERIVED_SHA256 = {
    "genai_config.json": "23a84b46d12a2ad36f585913bb3907f92d942c1792513e2db10e8f25ed94d977",
    "tokenizer.json": "521e67e7a9486b1f10e4b234e2471b75a7721ca15e992c5d57bf5969e51b2e1f",
    "tokenizer_config.json": "7c5ce2bda57333b8c5b6fb93dedce9e68ed0eb3edf8d8afdaaf26fbfb19d5ca2",
}
IMAGE = "orsetto-issue-28-proof:local"
RESULT_KEYS = {
    "passed", "stage", "error", "first_token_ms", "completion_ms", "updates",
    "terminal_results", "peak_working_set_bytes", "second_turn", "busy_rejected",
    "cancel_cleanup_ms", "timeout_cleanup_ms", "unavailable_model",
}
TRAINED_RESULT_KEYS = {
    "native_cancel_won", "native_cancel_cleanup_ms", "native_cancel_recovery",
    "native_timeout_won", "native_timeout_cleanup_ms", "native_timeout_recovery",
    "cached_restart_resolved", "cached_restart_turn",
}
AGENT_CASE_FLAGS = (
    "agent_valid", "agent_invalid", "agent_malformed", "agent_repeated", "agent_missing", "agent_denied",
)
AGENT_SUCCESS_FLAGS = set(AGENT_CASE_FLAGS)
AGENT_RESULT_KEYS = {"passed", "stage", "error", "agent_model_requests", "agent_tool_invocations"} | AGENT_SUCCESS_FLAGS
AGENT_DIAGNOSTIC_KEYS = {"agent_case", "agent_failure"}
AGENT_CASE_WITNESS_KEYS = {f"agent_witness_case_{case}" for case in range(1, 7)}
AGENT_OBSERVATION_BASE_KEYS = {"agent_observed_cases", "agent_model_requests", "agent_tool_invocations"} | AGENT_SUCCESS_FLAGS
AGENT_OBSERVATION_KEYS = AGENT_OBSERVATION_BASE_KEYS | AGENT_CASE_WITNESS_KEYS
SDK_ERROR_CATEGORIES = frozenset(range(9))
MANAGED_ERROR_CATEGORIES = frozenset(range(5))
AGENT_FAILURE_STAGES = {0, 2, 4, 16, 17, 18}
NATIVE_FAILURE_STAGES = {0, 2, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18}
HOST_STAGES = {20, 21, 22, 23, 30, 31, 32, 33, 34, 35, 36, 40, 41}


def validate_agent_observations(values):
    require(type(values) is dict and AGENT_OBSERVATION_BASE_KEYS <= set(values) <= AGENT_OBSERVATION_KEYS)
    require(all(type(value) in (int, float) and math.isfinite(value) and value == int(value)
                for value in values.values()))
    observed = values["agent_observed_cases"]
    require(observed in range(7))
    requests, invocations = values["agent_model_requests"], values["agent_tool_invocations"]
    require(0 <= invocations <= requests <= 18)
    require(requests >= observed + values["agent_valid"] + values["agent_repeated"])
    require(invocations >= values["agent_valid"] + values["agent_repeated"])
    for case, flag in enumerate(AGENT_CASE_FLAGS, 1):
        require(values[flag] in {0, 1})
        witness = values.get(f"agent_witness_case_{case}")
        if witness is not None:
            require(values[flag] == 0 and witness in range(1, 9))
        if case <= observed:
            require(values[flag] == 1 or witness in range(1, 7))
        else:
            require(values[flag] == 0 and (witness is None or (case == observed + 1 and witness in {7, 8})))


class ProofFailure(ValueError):
    def __init__(self, stage, error, sdk_error_category=None, managed_error_category=None, *,
                 container_category=None, artifact_category=None, exit_category=None,
                 oom_category=None, exit_detail=None, agent_case=None, agent_failure=None, agent_format=None,
                 agent_witness=None, agent_observations=None):
        require(stage in NATIVE_FAILURE_STAGES | HOST_STAGES | {1})
        require(error in {1, 2, 3, 4, 5, 6, 7})
        require(sdk_error_category is None or (stage == 5 and error == 4 and type(sdk_error_category) is int
                                               and sdk_error_category in SDK_ERROR_CATEGORIES))
        require(managed_error_category is None or (sdk_error_category == 0
                and type(managed_error_category) is int and managed_error_category in MANAGED_ERROR_CATEGORIES))
        diagnostics = (container_category, artifact_category, exit_category)
        require(all(value is None for value in diagnostics) or (
            stage == 34 and error == 5
            and all(type(value) is int for value in diagnostics)
            and container_category in {1, 2, 3} and artifact_category in {1, 2}
            and exit_category in {0, 1, 2, 3}))
        require((oom_category is None and exit_detail is None) or (
            stage == 34 and error == 5 and container_category == 3 and artifact_category == 1
            and type(oom_category) is int and oom_category in {0, 1, 2}
            and type(exit_detail) is int and exit_detail in {0, 1, 2, 3, 4, 5}))
        require((agent_case is None and agent_failure is None) or (
            stage == 17 and error in {1, 2, 3, 4}
            and type(agent_case) is int and agent_case in range(7)
            and type(agent_failure) is int and agent_failure in range(1, 9)))
        require(agent_format is None or (
            agent_failure == 2 and type(agent_format) is int and agent_format in range(1, 9)))
        require(agent_witness is None or (
            agent_failure == 3 and type(agent_witness) is int and agent_witness in range(1, 9)))
        if agent_observations is not None:
            require(stage == 17 and agent_case is not None)
            validate_agent_observations(agent_observations)
        super().__init__("Proof failed.")
        self.stage, self.error, self.cleanup_failed = int(stage), int(error), False
        self.sdk_error_category = sdk_error_category
        self.managed_error_category = managed_error_category
        self.container_category = container_category
        self.artifact_category = artifact_category
        self.exit_category = exit_category
        self.oom_category = oom_category
        self.exit_detail = exit_detail
        self.agent_case = agent_case
        self.agent_failure = agent_failure
        self.agent_format = agent_format
        self.agent_witness = agent_witness
        self.agent_observations = (None if agent_observations is None
                                   else {name: int(value) for name, value in agent_observations.items()})

    def report(self):
        result = {"passed": 0, "stage": self.stage, "error": self.error,
                  "cleanup_failed": int(self.cleanup_failed)}
        if self.sdk_error_category is not None:
            result["sdk_error_category"] = self.sdk_error_category
        if self.managed_error_category is not None:
            result["managed_error_category"] = self.managed_error_category
        if self.container_category is not None:
            result.update(container_category=self.container_category, artifact_category=self.artifact_category,
                          exit_category=self.exit_category)
        if self.oom_category is not None:
            result.update(oom_category=self.oom_category, exit_detail=self.exit_detail)
        if self.agent_case is not None:
            result.update(agent_case=self.agent_case, agent_failure=self.agent_failure)
        if self.agent_format is not None:
            result["agent_format"] = self.agent_format
        if self.agent_witness is not None:
            result["agent_witness"] = self.agent_witness
        if self.agent_observations is not None:
            result.update(self.agent_observations)
        return result


@contextmanager
def phase(stage, error=None):
    try:
        yield
    except ProofFailure:
        raise
    except Exception as failure:
        category = error if error is not None else (
            3 if isinstance(failure, subprocess.TimeoutExpired) else
            1 if isinstance(failure, ValueError) else 4)
        raise ProofFailure(stage, category) from None


def cleanup(operation, stage):
    previous = sys.exception()
    try:
        operation()
    except Exception:
        if isinstance(previous, ProofFailure):
            previous.cleanup_failed = True
        else:
            raise ProofFailure(stage, 7) from None
ENV_KEYS = {
    "PATH", "APP_UID", "ASPNETCORE_HTTP_PORTS", "DOTNET_RUNNING_IN_CONTAINER",
    "DOTNET_VERSION", "HOME", "TMPDIR", "XDG_CACHE_HOME", "XDG_CONFIG_HOME",
    "DOTNET_EnableDiagnostics", "DOTNET_CLI_TELEMETRY_OPTOUT", "DOTNET_NOLOGO",
    "ORSETTO_OFFLINE_PROOF",
}
SECCOMP = {
    "defaultAction": "SCMP_ACT_ALLOW",
    "architectures": ["SCMP_ARCH_X86_64"],
    "syscalls": [
        {
            "names": ["socket", "socketpair"],
            "action": "SCMP_ACT_ERRNO",
            "errnoRet": 13,
            "args": [{"index": 0, "value": 1, "op": "SCMP_CMP_NE"}],
        },
        {
            "names": [
                "setns", "unshare", "mount", "umount2", "open_by_handle_at",
                "ptrace", "process_vm_readv", "process_vm_writev", "bpf",
                "keyctl", "add_key", "request_key", "io_uring_setup",
                "io_uring_enter", "io_uring_register",
            ],
            "action": "SCMP_ACT_ERRNO",
            "errnoRet": 13,
        },
        {"names": ["clone3"], "action": "SCMP_ACT_ERRNO", "errnoRet": 38},
        *[
            {
                "names": ["clone"], "action": "SCMP_ACT_ERRNO", "errnoRet": 13,
                "args": [{"index": 0, "value": flag, "valueTwo": flag, "op": "SCMP_CMP_MASKED_EQ"}],
            }
            for flag in (0x00020000, 0x02000000, 0x04000000, 0x08000000,
                         0x10000000, 0x20000000, 0x40000000)
        ],
    ],
}


def require(condition):
    if not condition:
        raise ValueError("Proof condition failed.")


def require_hosted_runner():
    # These environment values are a misuse guard, not authenticated provenance.
    require(sys.platform == "linux" and os.environ.get("GITHUB_ACTIONS") == "true")
    require(os.environ.get("RUNNER_ENVIRONMENT") == "github-hosted")


def verify_blob(data, size, identity):
    require(len(data) == size)
    header = f"blob {size}\0".encode("ascii")
    require(hashlib.sha1(header + data).hexdigest() == identity)
    return data


def derive_assets(original):
    """Declare an existing printable token EOS; never modify graph bytes or IDs."""
    config = json.loads(original["genai_config.json"])
    tokenizer = json.loads(original["tokenizer.json"])
    settings = json.loads(original["tokenizer_config.json"])
    require(config["model"]["eos_token_id"] == 1 and config["model"]["vocab_size"] == 99)
    require(settings["eos_token"] == "\ue001")
    require(tokenizer["model"]["vocab"][","] == EOS_TOKEN)
    require([token["id"] for token in tokenizer["added_tokens"]] == [0, 1, 2])
    config["model"]["eos_token_id"] = EOS_TOKEN
    settings["eos_token"] = ","
    tokenizer["added_tokens"].append({
        "id": EOS_TOKEN, "content": ",", "single_word": False, "lstrip": False,
        "rstrip": False, "normalized": False, "special": True,
    })
    derived = dict(original)
    for name, value in [
        ("genai_config.json", config), ("tokenizer.json", tokenizer),
        ("tokenizer_config.json", settings),
    ]:
        derived[name] = (json.dumps(value, ensure_ascii=True, indent=2) + "\n").encode("utf-8")
    return derived


def validate_derived_assets(derived):
    for name, identity in DERIVED_SHA256.items():
        require(hashlib.sha256(derived[name]).hexdigest() == identity)
    size, identity = ASSETS["decoder.onnx"]
    verify_blob(derived["decoder.onnx"], size, identity)


def reference(prompt, eos=EOS_TOKEN, budget=OUTPUT_BUDGET):
    require(all(32 <= ord(character) <= 126 for character in prompt))
    total, length, output = sum(ord(character) - 29 for character in prompt), len(prompt), []
    for _ in range(budget):
        token = 3 + (total + 7 * length) % 95
        if token == eos:
            return "".join(output)
        output.append(chr(token + 29))
        total += token
        length += 1
    raise ValueError("No natural-stop fixture within the output budget.")


class RefuseRedirects(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, request, response, code, message, headers, destination):
        return None


def fetch(path, size, identity):
    # No SDK/catalog, auth headers, cookies, proxy credentials, or unbounded fetch.
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), RefuseRedirects())
    url = f"https://raw.githubusercontent.com/microsoft/Foundry-Local/{COMMIT}/{path}"
    with opener.open(url, timeout=30) as response:
        require(response.geturl() == url)
        return verify_blob(response.read(size + 1), size, identity)


def command(*args, timeout=600):
    environment = {
        "PATH": os.environ.get("PATH", ""),
        "DOCKER_CONFIG": str(Path(__file__).resolve().parent / ".proof-context" / "docker-config"),
    }
    return subprocess.run(args, check=True, stdout=subprocess.PIPE,
                          stderr=subprocess.PIPE, timeout=timeout, env=environment).stdout


def validate_container(info, offline, trained=False, agent=False):
    require(type(agent) is bool and (not agent or (offline and trained)))
    host, config = info["HostConfig"], info["Config"]
    memory = (6 if agent else 4 if offline and trained else 2) * 1024**3
    require(host["Memory"] == memory and host["MemorySwap"] == memory)
    require(host["NetworkMode"] == "none" and host["LogConfig"]["Type"] == "none")
    require(host["Dns"] == ["127.0.0.1"] and config["Hostname"] == "orsetto-offline-proof")
    require(config["User"] == "1654:1654" and not config.get("Volumes"))
    require(not host["Privileged"] and not host["ReadonlyRootfs"])
    require(host["CapDrop"] == ["ALL"] and not host.get("CapAdd"))
    require(not host.get("Binds") and not host.get("Devices") and not host.get("VolumesFrom"))
    require(not host.get("PortBindings") and not host.get("PublishAllPorts"))
    require(host.get("PidMode", "") == "" and host["IpcMode"] == "private")
    require(host["CgroupnsMode"] == "private")
    require(not host.get("Tmpfs") and not info["Mounts"])
    security = host["SecurityOpt"]
    require("no-new-privileges" in security or "no-new-privileges=true" in security)
    require(len(security) == (2 if offline else 1))
    require(any(item.startswith("seccomp=") for item in security) == offline)
    environment = dict(item.split("=", 1) for item in config["Env"])
    require(set(environment) <= ENV_KEYS)
    require(environment["HOME"] == "/state" and environment["DOTNET_EnableDiagnostics"] == "0")
    require(environment["ORSETTO_OFFLINE_PROOF"] == "1")
    require(config["Entrypoint"] == ["dotnet", "/app/OfflineInference.dll"])
    mode = "--agent" if agent else "--trained" if trained else "--offline"
    require(config["Cmd"] == [mode if offline else "--positive"])


def read_result(archive, offline, trained=False, agent=False):
    require(type(agent) is bool and (not agent or (offline and trained)))
    require(len(archive) < 32768)
    with tarfile.open(fileobj=io.BytesIO(archive)) as bundle:
        members = bundle.getmembers()
        require(len(members) == 1 and members[0].isfile() and members[0].size < 4096)
        source = bundle.extractfile(members[0])
        require(source is not None)
        result = json.loads(source.read())
    expected_keys = AGENT_RESULT_KEYS if agent else RESULT_KEYS | (TRAINED_RESULT_KEYS if trained else set())
    require(type(result) is dict and set(result) <= expected_keys
            | {"sdk_error_category", "managed_error_category"}
            | (AGENT_DIAGNOSTIC_KEYS | AGENT_OBSERVATION_KEYS | {"agent_format", "agent_witness"} if agent else set()))
    require(all(type(value) in (int, float) and math.isfinite(value) and 0 <= value <= 2**53
                for value in result.values()))
    require(result.get("passed") in {0, 1})
    observations = set(result) & (AGENT_CASE_WITNESS_KEYS | {"agent_observed_cases"})
    if observations:
        require(agent and result["passed"] == 0 and result.get("stage") == 17
                and AGENT_DIAGNOSTIC_KEYS <= set(result))
        validate_agent_observations({name: result[name] for name in AGENT_OBSERVATION_KEYS if name in result})
    if set(result) & (AGENT_DIAGNOSTIC_KEYS | {"agent_format", "agent_witness"}):
        require(agent and result["passed"] == 0 and result.get("stage") == 17
                and result.get("error") in {1, 2, 3, 4})
        require(AGENT_DIAGNOSTIC_KEYS <= set(result)
                and result["agent_case"] in range(7) and result["agent_failure"] in range(1, 9))
        if "agent_format" in result:
            require(result["agent_failure"] == 2 and result["agent_format"] in range(1, 9))
        if "agent_witness" in result:
            require(result["agent_failure"] == 3 and result["agent_witness"] in range(1, 9))
    if "sdk_error_category" in result:
        require(offline and result["passed"] == 0 and result.get("stage") == 5 and result.get("error") == 4)
        require(type(result["sdk_error_category"]) is int
                and result["sdk_error_category"] in SDK_ERROR_CATEGORIES)
    if "managed_error_category" in result:
        require(result.get("sdk_error_category") == 0 and type(result["managed_error_category"]) is int
                and result["managed_error_category"] in MANAGED_ERROR_CATEGORIES)
    if result["passed"] == 0:
        stages = AGENT_FAILURE_STAGES if agent else NATIVE_FAILURE_STAGES - {16, 17, 18} if offline else {0, 1}
        require(result.get("stage") in stages)
        require(result.get("stage") not in {13, 14, 15} or trained)
        require(result.get("error") in {1, 2, 3, 4})
        names = ["passed", "stage", "error"]
        names.extend(name for name in ("sdk_error_category", "managed_error_category") if name in result)
        names.extend(name for name in ("agent_case", "agent_failure", "agent_format", "agent_witness") if name in result)
        if observations:
            names.extend(name for name in AGENT_OBSERVATION_KEYS if name in result)
        return {name: int(result[name]) for name in names}
    require(result.get("error") == 0 and result.get("stage") == (3 if offline else 1))
    if offline:
        require(set(result) == expected_keys)
        if agent:
            require(all(result[name] == 1 for name in AGENT_SUCCESS_FLAGS))
            require(result["agent_model_requests"] == 8 and result["agent_tool_invocations"] == 2)
            return result
        require(result["updates"] >= (1 if trained else 2) and result["terminal_results"] == 1)
        require(all(result[name] == 1 for name in ("second_turn", "busy_rejected", "unavailable_model")))
        require(result["first_token_ms"] <= result["completion_ms"] < (180000 if trained else 15000))
        require(result["cancel_cleanup_ms"] < (10000 if trained else 5000)
                and result["timeout_cleanup_ms"] < (10000 if trained else 5000))
        if trained:
            require(result["native_cancel_won"] == 1 and result["native_cancel_recovery"] == 1)
            require(result["native_cancel_cleanup_ms"] < 10000)
            require(result["native_timeout_won"] == 1 and result["native_timeout_recovery"] == 1)
            require(result["native_timeout_cleanup_ms"] < 10000)
            require(result["cached_restart_resolved"] == 1 and result["cached_restart_turn"] == 1)
    return result


def classify_exit(status):
    if type(status) is not bytes or not 1 <= len(status) <= 3 or not status.isdigit():
        return 0
    value = int(status)
    if value > 255 or str(value).encode("ascii") != status:
        return 0
    if value == 0:
        return 1
    return 2 if value < 128 else 3


def classify_exit_detail(status):
    category = classify_exit(status)
    if category == 0:
        return 0
    if category == 1:
        return 1
    if status == b"137":
        return 2
    if status == b"139":
        return 3
    return 4 if category == 3 else 5


def inspect_oom(identifier):
    try:
        value = command("docker", "inspect", "--format", "{{json .State.OOMKilled}}", identifier, timeout=30).strip()
    except (OSError, subprocess.SubprocessError):
        return 0
    return {b"true": 1, b"false": 2}.get(value, 0)


def read_container_result(identifier, exit_code, offline, trained, agent=False):
    categories = {
        "container_category": 1 if not offline else (3 if trained else 2),
        "exit_category": classify_exit(exit_code),
    }
    try:
        archive = command("docker", "cp", f"{identifier}:/state/result.json", "-", timeout=30)
    except Exception:
        if offline and trained:
            categories.update(oom_category=inspect_oom(identifier), exit_detail=classify_exit_detail(exit_code))
        raise ProofFailure(34, 5, artifact_category=1, **categories) from None
    try:
        return read_result(archive, offline, trained, agent=agent)
    except Exception:
        raise ProofFailure(34, 5, artifact_category=2, **categories) from None


def run_container(seccomp, offline, trained=False, image=IMAGE, model_directory=None, agent=False):
    require_hosted_runner()
    require(type(agent) is bool and (not agent or (offline and trained)))
    require((model_directory is not None) == (trained and offline))
    memory = "6g" if agent else "4g" if trained and offline else "2g"
    identifier = None
    try:
        args = [
            "docker", "create", "--platform", "linux/amd64", "--pull", "never", "--network", "none",
            "--dns", "127.0.0.1", "--hostname", "orsetto-offline-proof",
            "--log-driver", "none", "--cap-drop", "ALL",
            "--security-opt", "no-new-privileges", "--ipc", "private",
            "--cgroupns", "private", "--user", "1654:1654",
            "--pids-limit", "128", "--memory", memory, "--memory-swap", memory,
            "--cpus", "2", "--ulimit", "core=0",
        ]
        if offline:
            args += ["--security-opt", f"seccomp={seccomp}"]
        mode = "--agent" if agent else "--trained" if trained else "--offline"
        args += [image, mode if offline else "--positive"]
        with phase(30):
            identifier = command(*args).decode("ascii").strip()
            require(len(identifier) == 64 and all(c in "0123456789abcdef" for c in identifier))
        with phase(31):
            if model_directory is not None:
                command("docker", "cp", f"{model_directory}/.", f"{identifier}:/model", timeout=120)
            info = json.loads(command("docker", "inspect", identifier))[0]
            validate_container(info, offline, trained, agent=agent)
        # This is the first start of the container, after inspecting its settings.
        with phase(32):
            command("docker", "start", identifier, timeout=30)
        with phase(33):
            exit_code = command("docker", "wait", identifier, timeout=720 if trained else 120).strip()
        result = read_container_result(identifier, exit_code, offline, trained, agent=agent)
        if result["passed"] == 0:
            raise ProofFailure(result["stage"], result["error"], result.get("sdk_error_category"),
                               result.get("managed_error_category"), agent_case=result.get("agent_case"),
                               agent_failure=result.get("agent_failure"), agent_format=result.get("agent_format"),
                               agent_witness=result.get("agent_witness"),
                               agent_observations=({name: result[name] for name in AGENT_OBSERVATION_KEYS if name in result}
                                                   if "agent_observed_cases" in result else None))
        with phase(35, error=6):
            require(exit_code == b"0")
        return result
    finally:
        if identifier:
            # Never reconnect, restart, inspect logs, or copy telemetry/cache directories.
            cleanup(lambda: command("docker", "rm", "--force", "--volumes", identifier, timeout=30), 36)


def main():
    with phase(20):
        require(sys.argv[1:] == ["--run"])
        require_natural_stop_fixture()
        require_hosted_runner()
        root = Path(__file__).resolve().parent
        context = root / ".proof-context"
        require(not context.exists())
    with phase(21):
        context.mkdir()
    image_built = False
    try:
        with phase(21):
            (context / "OfflineInference").mkdir()
            (context / "Desktop").mkdir()
            (context / "model").mkdir()
            (context / "docker-config").mkdir()
            for name in ("OfflineInference.csproj", "NuGet.Config", "Program.cs", "TrainedProof.cs",
                         "InitializationDiagnostics.cs", "BoundedAgentTurn.cs", "LocalAgentProof.cs",
                         "packages.lock.json"):
                source = root / name
                require(source.is_file() and not source.is_symlink())
                shutil.copyfile(source, context / "OfflineInference" / name)
            for name in ("StreamingChatClient.cs", "FoundryLocalStreamingBackend.cs"):
                source = root.parent / "Desktop" / name
                require(source.is_file() and not source.is_symlink())
                shutil.copyfile(source, context / "Desktop" / name)
            shutil.copyfile(root / "Dockerfile", context / "Dockerfile")
        with phase(22):
            original = {name: fetch(f"{FIXTURE}/{name}", size, identity)
                        for name, (size, identity) in ASSETS.items()}
            derived = derive_assets(original)
            validate_derived_assets(derived)
            for name, data in derived.items():
                (context / "model" / name).write_bytes(data)
            provenance = {
                "source_commit": COMMIT, "derivation": "metadata-only-eos15-v1",
                "model_id": "orsetto-tiny-eos15-generic-cpu:1", "eos_token_id": EOS_TOKEN,
                "source_git_blobs": {name: identity for name, (_, identity) in ASSETS.items()},
                "derived_sha256": DERIVED_SHA256, "onnx_graph_modified": False,
            }
            (context / "model" / "DERIVATION.json").write_text(
                json.dumps(provenance, sort_keys=True, indent=2) + "\n", encoding="utf-8")
            (context / "model" / "LICENSE").write_bytes(
                fetch("LICENSE", 11863, "2bd4b6fe7c031509a65a10cc7d12e33b3e53ea3c"))
            seccomp = context / "seccomp.json"
            seccomp.write_text(json.dumps(SECCOMP), encoding="utf-8")
        with phase(23):
            command("docker", "build", "--platform", "linux/amd64", "--tag", IMAGE, str(context))
        image_built = True
        result = prove(seccomp)
    finally:
        try:
            cleanup(lambda: shutil.rmtree(context), 40)
        finally:
            if image_built:
                cleanup(lambda: command("docker", "image", "rm", IMAGE, timeout=30), 41)
    print(json.dumps(result, sort_keys=True))


def prove(seccomp):
    run_container(seccomp, offline=False)
    return run_container(seccomp, offline=True)


def require_natural_stop_fixture():
    validate_natural_stop_reference()


def validate_natural_stop_reference():
    # Static predictions, not native inference: both disclosed prompts must reach EOS.
    require(reference(FIRST_PROMPT) == FIRST_TEXT)
    require(reference(SECOND_PROMPT) == SECOND_TEXT)
    require(len(SECOND_PROMPT) + OUTPUT_BUDGET < 128)


def entrypoint():
    try:
        main()
        return 0
    except ProofFailure as failure:
        print(json.dumps(failure.report(), sort_keys=True), file=sys.stderr)
        return 1
    except Exception:
        # Unexpected defects still export only fixed codes, never exception payloads.
        print(json.dumps(ProofFailure(20, 4).report(), sort_keys=True), file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(entrypoint())
