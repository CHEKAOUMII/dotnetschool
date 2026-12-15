#!/usr/bin/env python3
"""Static check for the optional multi-school release overlay.

Does not contact a host, registry, database, or Docker daemon, and never
prints secret values. With no arguments it checks the repository examples.
With an environment file it checks that file: a file that does not set
MULTISCHOOL_ENABLED=true is a single-school deploy and passes.
"""

from __future__ import annotations

import re
import sys
from pathlib import Path

FLOOR = (0, 3, 0)
SECRET_KEY = re.compile(r"(password|secret|connectionstring|token|apikey|privatekey)", re.IGNORECASE)
ROOT = Path(__file__).resolve().parents[3]


def main() -> int:
    if len(sys.argv) > 2:
        print("ERROR: usage: verify-multischool-release-config.py [environment-file]", file=sys.stderr)
        return 2
    if len(sys.argv) == 2:
        return check_env_file(Path(sys.argv[1]))
    return check_repository()


def check_repository() -> int:
    errors: list[str] = []
    props = ROOT / "dotnet" / "Directory.Build.props"
    text = props.read_text(encoding="utf-8")
    if "<Version>0.3.0</Version>" not in text:
        errors.append("dotnet/Directory.Build.props must set the candidate Version to 0.3.0.")

    compose = (ROOT / "deploy" / "postgresql" / "docker-compose.yml").read_text(encoding="utf-8")
    required = [
        "MultiSchool__Enabled:",
        "MultiSchool__MinClientVersion:",
        "MultiSchool__TenantCredentials__0__EnvironmentVariable:",
        "MultiSchool__TenantCredentials__1__EnvironmentVariable:",
        'CandidateMultiSchool__Enabled: "false"',
        "Invitations__Enabled:",
        "OfficeBindings__RequireOfficeBinding:",
        "Tenancy__RequireOfficeBinding:",
        "PENCIL2_MULTISCHOOL_REGISTRY_READER_CS:",
        "PENCIL2_MULTISCHOOL_STORAGE_ROOT:",
        "PENCIL2_MULTISCHOOL_INVITATION_ACTIVATION_CS:",
        "multischool_storage:/var/lib/pencil2/multischool",
    ]
    errors.extend(f"docker-compose.yml is missing {item}" for item in required if item not in compose)

    staging = (ROOT / "deploy" / "postgresql" / "docker-compose.staging.yml").read_text(encoding="utf-8")
    if 'MultiSchool__Enabled: "false"' not in staging or 'CandidateMultiSchool__Enabled: "false"' not in staging:
        errors.append("docker-compose.staging.yml must keep production and candidate multi-school disabled.")
    if "pencil2_staging_multischool_storage" not in staging:
        errors.append("staging must use its own multi-school storage volume name.")

    example = ROOT / "deploy" / "postgresql" / "multischool" / "appsettings.multischool.example.json"
    example_text = example.read_text(encoding="utf-8")
    if '"Enabled": true' in example_text:
        errors.append("the multi-school example must keep every switch disabled.")
    for line in example_text.splitlines():
        if SECRET_KEY.search(line) and "NO secrets" not in line and "_comment" not in line:
            errors.append("the multi-school example contains a secret-like key.")
            break

    env_example = (ROOT / "deploy" / "postgresql" / ".env.example").read_text(encoding="utf-8")
    for line in env_example.splitlines():
        stripped = line.strip()
        if stripped.startswith("#") or not stripped:
            continue
        if stripped.startswith("MULTISCHOOL_ENABLED=") and stripped.split("=", 1)[1].strip().lower() == "true":
            errors.append(".env.example must not enable multi-school.")

    return finish(errors, "PASS: multi-school release examples stay opt-in and secret-free.")


def check_env_file(path: Path) -> int:
    if not path.is_file():
        print(f"ERROR: environment file is missing: {path}", file=sys.stderr)
        return 1
    values = parse_env(path)
    if values.get("MULTISCHOOL_ENABLED", "false").lower() != "true":
        print("PASS: single-school deploy; multi-school overlay is not enabled.")
        return 0

    errors: list[str] = []
    if values.get("CANDIDATE_MULTISCHOOL_ENABLED", "false").lower() == "true":
        errors.append("CANDIDATE_MULTISCHOOL_ENABLED must stay false when production multi-school is enabled.")

    version = values.get("MULTISCHOOL_MIN_CLIENT_VERSION", "0.3.0")
    parsed = parse_version(version)
    if parsed is None or parsed < FLOOR:
        errors.append("MULTISCHOOL_MIN_CLIENT_VERSION must be a version at or above 0.3.0.")

    registry = values.get("PENCIL2_MULTISCHOOL_REGISTRY_READER_CS", "")
    if not connection_shape_ok(registry):
        errors.append("PENCIL2_MULTISCHOOL_REGISTRY_READER_CS must be set to a single-host PostgreSQL connection string.")

    storage = values.get("PENCIL2_MULTISCHOOL_STORAGE_ROOT", "")
    if storage.rstrip("/") != "/var/lib/pencil2/multischool":
        errors.append("PENCIL2_MULTISCHOOL_STORAGE_ROOT must match the persistent Compose volume mount.")

    if values.get("INVITATIONS_ENABLED", "false").lower() == "true" and not connection_shape_ok(
        values.get("PENCIL2_MULTISCHOOL_INVITATION_ACTIVATION_CS", "")
    ):
        errors.append("INVITATIONS_ENABLED=true requires PENCIL2_MULTISCHOOL_INVITATION_ACTIVATION_CS.")

    office = values.get("OFFICE_BINDINGS_REQUIRE", "false").lower()
    tenancy = values.get("TENANCY_REQUIRE_OFFICE_BINDING", office).lower()
    if office not in ("true", "false") or tenancy not in ("true", "false"):
        errors.append("office-binding switches must be true or false.")
    elif office != tenancy:
        errors.append("OFFICE_BINDINGS_REQUIRE and TENANCY_REQUIRE_OFFICE_BINDING disagree.")
    errors.extend(optional_range("OFFICE_BINDINGS_DEFAULT_ENROLLMENT_HOURS", values, 1, 168))
    errors.extend(optional_range("OFFICE_BINDINGS_MAX_ACTIVE", values, 1, 2000))

    slots = credential_slots(values)
    if not slots:
        errors.append("at least one complete MULTISCHOOL_TENANT_<n>_* reference is required.")
    seen_triples: set[tuple[str, str, str]] = set()
    seen_variables: set[str] = set()
    for index, slot in slots:
        if slot is None:
            errors.append(f"MULTISCHOOL_TENANT_{index} reference is incomplete.")
            continue
        cluster, ref, version_text, variable = slot
        if index not in (0, 1) or variable not in ("PENCIL2_TENANT_SECRET_0", "PENCIL2_TENANT_SECRET_1"):
            errors.append(f"MULTISCHOOL_TENANT_{index} is not wired to an available Compose secret slot.")
            continue
        if (cluster, ref, version_text) in seen_triples or variable in seen_variables:
            errors.append(f"MULTISCHOOL_TENANT_{index} repeats a credential identity.")
        seen_triples.add((cluster, ref, version_text))
        seen_variables.add(variable)
        secret = values.get(variable, "")
        if not connection_shape_ok(secret):
            errors.append(f"{variable} must be set to that tenant's connection string.")

    return finish(errors, "PASS: multi-school release configuration is complete and secret-free in this report.")


def credential_slots(values: dict[str, str]) -> list[tuple[int, tuple[str, str, str, str] | None]]:
    indexes = set()
    for key in values:
        match = re.fullmatch(r"MULTISCHOOL_TENANT_(\d+)_(CLUSTER_ID|CREDENTIAL_REF|CREDENTIAL_VERSION|ENVIRONMENT_VARIABLE)", key)
        if match:
            indexes.add(int(match.group(1)))
    slots: list[tuple[int, tuple[str, str, str, str] | None]] = []
    for index in sorted(indexes):
        parts = [
            values.get(f"MULTISCHOOL_TENANT_{index}_CLUSTER_ID", ""),
            values.get(f"MULTISCHOOL_TENANT_{index}_CREDENTIAL_REF", ""),
            values.get(f"MULTISCHOOL_TENANT_{index}_CREDENTIAL_VERSION", ""),
            values.get(f"MULTISCHOOL_TENANT_{index}_ENVIRONMENT_VARIABLE", ""),
        ]
        if not any(part.strip() for part in parts):
            continue
        if not all(part.strip() for part in parts) or not parts[2].isdigit() or int(parts[2]) < 1:
            slots.append((index, None))
        else:
            slots.append((index, (parts[0].strip(), parts[1].strip(), parts[2].strip(), parts[3].strip())))
    return slots


def optional_range(name: str, values: dict[str, str], low: int, high: int) -> list[str]:
    text = values.get(name)
    if text is None or text == "":
        return []
    if not text.isdigit() or not low <= int(text) <= high:
        return [f"{name} must be a whole number from {low} to {high}."]
    return []


def connection_shape_ok(value: str) -> bool:
    if not value or any(char in value for char in "\r\n"):
        return False
    lowered = value.lower()
    host = lowered
    for marker in ("host=", "server="):
        if marker in lowered:
            host = lowered.split(marker, 1)[1].split(";", 1)[0]
            break
    return (
        ("host=" in lowered or "server=" in lowered)
        and "database=" in lowered
        and "username=" in lowered
        and "password=" in lowered
        and "," not in host
    )


def parse_version(text: str) -> tuple[int, ...] | None:
    parts = text.split(".")
    if not 2 <= len(parts) <= 4 or not all(part.isdigit() for part in parts):
        return None
    return tuple(int(part) for part in parts)


def parse_env(path: Path) -> dict[str, str]:
    values: dict[str, str] = {}
    for raw in path.read_text(encoding="utf-8").splitlines():
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        if line.startswith("export "):
            line = line[7:].strip()
        if "=" not in line:
            continue
        key, value = line.split("=", 1)
        value = value.strip()
        if len(value) >= 2 and value[0] == value[-1] and value[0] in "'\"":
            value = value[1:-1]
        values[key.strip()] = value
    return values


def finish(errors: list[str], success: str) -> int:
    if errors:
        for error in errors:
            print(f"ERROR: {error}", file=sys.stderr)
        return 1
    print(success)
    return 0


if __name__ == "__main__":
    sys.exit(main())
