#!/usr/bin/env python3
"""Run the build and quality checks shared by CI and the release script."""

import subprocess
from typing import NamedTuple, Optional, Tuple


class QualityCheck(NamedTuple):
    name: str
    success: str
    command: Tuple[str, ...]
    fail_if: Optional[str] = None


QUALITY_CHECKS = (
    QualityCheck("Restore", "packages restored", ("dotnet", "restore")),
    QualityCheck("Format", "code style clean", ("dotnet", "format", "--verify-no-changes", "--no-restore")),
    QualityCheck(
        "Build",
        "release build, warnings as errors",
        (
            "dotnet", "build", "-c", "Release", "--no-restore", "-warnaserror",
            "-p:EnforceCodeStyleInBuild=true", "-p:AnalysisLevel=latest",
        ),
    ),
    QualityCheck("Test", "tests passed", ("dotnet", "test", "-c", "Release", "--no-build")),
    QualityCheck(
        "Vulnerabilities",
        "no vulnerable NuGet packages",
        ("dotnet", "list", "package", "--vulnerable", "--include-transitive"),
        fail_if="has the following vulnerable packages",
    ),
)


def run_quality_check(check):
    try:
        result = subprocess.run(check.command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    except OSError as error:
        return False, str(error)
    output = result.stdout.strip()
    passed = result.returncode == 0 and (check.fail_if is None or check.fail_if not in output)
    return passed, output or f"Command exited with status {result.returncode}."


def main():
    for check in QUALITY_CHECKS:
        print(f"{check.name}: {' '.join(check.command)}", flush=True)
        passed, output = run_quality_check(check)
        print(output, flush=True)
        if not passed:
            return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
