#!/usr/bin/env python3
"""Build a test-only Windows harness archive from exactly one tracked Git tree."""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import tempfile
import zipfile


def run(args, cwd, **kwargs):
    return subprocess.run(args, cwd=cwd, check=True, **kwargs)


def git(root, *args):
    return run(['git', *args], root, capture_output=True, text=True).stdout.strip()


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', required=True, type=Path)
    parser.add_argument('--expected-commit', required=True)
    parser.add_argument('--expected-tree')
    args = parser.parse_args()
    if not re.fullmatch(r'[0-9a-f]{40}', args.expected_commit):
        parser.error('Expected exact 40-character Git commit.')
    root = Path(__file__).resolve().parents[2]
    commit = git(root, 'rev-parse', 'HEAD')
    tree = git(root, 'rev-parse', 'HEAD^{tree}')
    if commit != args.expected_commit or args.expected_tree is not None and tree != args.expected_tree:
        raise SystemExit('Checked-out commit/tree differs from expected source.')
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    basename = f'RF20-CQ24-synthetic-paired-{commit[:12]}.zip'
    final = output / basename
    hashfile = output / (basename + '.sha256')
    if final.exists() or hashfile.exists():
        raise SystemExit('Refusing to overwrite a qualification package.')
    env = dict(os.environ, CI='true', DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false')
    with tempfile.TemporaryDirectory(prefix='library-native-qualification-') as temp:
        base = Path(temp)
        checkout = base / 'repo'
        checkout.mkdir()
        # Only committed source is used; never include an untracked binary, modified
        # local project file, media, credentials, or arbitrary path from caller.
        raw = run(['git', 'archive', '--format=tar', commit], root, capture_output=True).stdout
        with tarfile.open(fileobj=io.BytesIO(raw)) as archive:
            archive.extractall(checkout, filter='data')
        sdk_config = checkout / 'global.json'
        sdk_settings = json.loads(sdk_config.read_text())
        sdk_expected = sdk_settings['sdk']['version']
        # The runner may have a newer SDK patch preinstalled. Force exact SDK
        # selection only in this disposable archive, without modifying repository
        # global.json or the source tree used by product builds.
        sdk_settings['sdk']['rollForward'] = 'disable'
        sdk_config.write_text(json.dumps(sdk_settings) + '\n', encoding='utf-8')
        sdk_actual = run(['dotnet', '--version'], checkout, capture_output=True, text=True).stdout.strip()
        if sdk_actual != sdk_expected:
            raise SystemExit(f'Exact pinned SDK {sdk_expected} required; saw {sdk_actual}.')
        companion = checkout / 'companion/Library.Companion'
        run(['dotnet', 'build', str(companion / 'Library.Companion.csproj'), '-c', 'Release'], checkout, env=env)
        package = base / 'package'
        source = package / 'source'
        source.mkdir(parents=True)
        for name, origin in [('Library.Companion.dll', companion / 'bin/Release/net10.0/Library.Companion.dll'),
                             ('Library.Execution.dll', checkout / 'shared/Library.Execution/bin/Release/net10.0/Library.Execution.dll'),
                             ('LICENSE-Library.txt', checkout / 'LICENSE')]:
            shutil.copyfile(origin, package / name)
        harness = checkout / 'tests/Library.NativeCandidateQualification'
        synthetic_clock = package / 'fixtures/optional-editorial-clock'
        synthetic_clock.mkdir(parents=True)
        fixture_source = checkout / 'companion/Library.Companion.Tests/Fixtures/OptionalEditorialClock'
        for name in ('invented.mkv.gz', 'README.md'):
            shutil.copyfile(fixture_source / name, synthetic_clock / name)

        synthetic_clock_gpu = package / 'fixtures/optional-editorial-clock-gpu'
        synthetic_clock_gpu.mkdir(parents=True)
        gpu_fixture_source = checkout / 'companion/Library.Companion.Tests/Fixtures/OptionalEditorialClockGpu'
        gpu_parts = [gpu_fixture_source / f'invented.mkv.gz.part{i:02d}' for i in range(12)]
        if sorted(gpu_fixture_source.glob('invented.mkv.gz.part*')) != gpu_parts:
            raise SystemExit('Exact invented GPU fixture chunk list required.')
        gpu_gzip = synthetic_clock_gpu / 'invented.mkv.gz'
        with gpu_gzip.open('xb') as out:
            for i, part in enumerate(gpu_parts):
                data = part.read_bytes()
                if len(data) != (393216 if i < 11 else 140398):
                    raise SystemExit(f'Unexpected invented GPU fixture chunk size: {part.name}')
                out.write(data)
        if gpu_gzip.stat().st_size != 4465774 or digest(gpu_gzip) != '220e78ca25b193f57b6a1619ffa44f88a4b4b45c0a157e6087cb08c1694f3530':
            raise SystemExit('Invented GPU fixture gzip digest differs.')
        shutil.copyfile(gpu_fixture_source / 'README.md', synthetic_clock_gpu / 'README.md')

        for name in ('Rf20Harness.cs', 'AvcSourceProofHarness.cs', 'AvcSourceReadOnlyHarness.cs', 'HevcOutputProofHarness.cs', 'AvcReviewedPpsProofHarness.cs', 'ReviewedPpsCandidateHarness.cs', 'ReviewedPpsLocalInvocation.cs', 'ReviewedPpsLocalInvocationHarness.cs', 'HevcMismatchDiagnosticHarness.cs', 'HevcMismatchDiagnosticNativeTest.cs', 'DtsDurationDiagnosticHarness.cs', 'ReviewedPpsRetainedRequalificationHarness.cs', 'AbandonedReviewedPpsRecoveryHarness.cs', 'AbandonedRecoverySupervisor.cs', 'AbandonedReviewedPpsRecoveryNativeTest.cs', 'AbandonedReviewedPpsCompletionHarness.cs', 'AbandonedReviewedPpsCompletionNativeTest.cs', 'Rf20Harness.csproj'):
            shutil.copyfile(harness / name, source / name)
        for name in ('run.ps1', 'run-avc-proof.ps1', 'run-avc-readonly-proof.ps1', 'run-hevc-proof.ps1', 'run-avc-reviewed-pps-proof.ps1', 'run-avc-reviewed-pps-readonly-proof.ps1', 'run-reviewed-pps-candidate.ps1', 'run-reviewed-pps-local-invocation.ps1', 'run-reviewed-pps-local-invocation-test.ps1', 'run-hevc-mismatch-diagnostic.ps1', 'run-hevc-mismatch-diagnostic-test.ps1', 'run-dts-duration-diagnostic.ps1', 'run-reviewed-pps-retained-requalification.ps1', 'run-reviewed-pps-abandoned-verification.ps1', 'run-reviewed-pps-abandoned-supervised.ps1', 'run-abandoned-reviewed-pps-recovery-test.ps1', 'run-reviewed-pps-abandoned-completion.ps1', 'run-reviewed-pps-abandoned-completion-supervised.ps1', 'run-abandoned-reviewed-pps-completion-test.ps1', 'run-reviewed-pps-completed-dts-inspection.ps1', 'README.md'):
            shutil.copyfile(harness / name, package / name)
        (source / 'QualificationProvenance.cs').write_text(
            f'// Generated from exact checked-out Git source tree.\ninternal static class QualificationProvenance {{\n'
            f'    internal const string Commit = "{commit}";\n    internal const string Tree = "{tree}";\n'
            '    internal const string InstalledReleaseVersion = "";\n    internal const string InstalledReleaseManifestSha256 = "";\n}\n', encoding='utf-8')
        run(['dotnet', 'build', str(source / 'Rf20Harness.csproj'), '-c', 'Release'], checkout, env=env)
        compiled = source / 'bin/Release/net10.0'
        shutil.copyfile(compiled / 'Rf20Harness.dll', package / 'Rf20Harness.dll')
        for name in ('Library.Companion.dll', 'Library.Execution.dll'):
            if digest(compiled / name) != digest(package / name):
                raise SystemExit(f'Harness worker reference changed: {name}')
        shutil.rmtree(source / 'bin')
        shutil.rmtree(source / 'obj')
        # Isolated console only; include self-contained win-x64 publish
        # with its private .NET/ASP.NET and SQLite runtime dependencies.
        # Never install a system runtime or host the API.
        # Build from the same archived source with the exact generated
        # commit/tree provenance already compiled into the primary harness.
        receipt = checkout / 'tests/Library.NativeReceiptQualification'
        receipt_output = package / 'receipt-roundtrip'
        run(['dotnet', 'publish', str(receipt / 'NativeReceiptQualification.csproj'), '-c', 'Release',
             '-r', 'win-x64', '--self-contained', 'true', '-o', str(receipt_output),
             '-p:QualificationProvenanceFile=' + str(source / 'QualificationProvenance.cs')], checkout, env=env)
        for required in ('NativeReceiptQualification.exe', 'NativeReceiptQualification.dll',
                         'NativeReceiptQualification.runtimeconfig.json', 'Library.Api.dll',
                         'Library.Companion.dll', 'Library.Execution.dll', 'e_sqlite3.dll',
                         'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll', 'System.Private.CoreLib.dll',
                         'Microsoft.AspNetCore.Hosting.dll'):
            if not (receipt_output / required).is_file():
                raise SystemExit(f'Missing receipt-roundtrip runtime dependency: {required}')
        runtime_config = json.loads((receipt_output / 'NativeReceiptQualification.runtimeconfig.json').read_text())
        runtime_options = runtime_config['runtimeOptions']
        frameworks = {item['name']: item['version'] for item in runtime_options.get('includedFrameworks', [])}
        if ('framework' in runtime_options or 'frameworks' in runtime_options or
                set(frameworks) != {'Microsoft.NETCore.App', 'Microsoft.AspNetCore.App'} or
                any(not re.fullmatch(r'10\.0\.\d+', version) for version in frameworks.values())):
            raise SystemExit('Receipt roundtrip must carry exact self-contained .NET and ASP.NET 10 runtime frameworks.')
        receipt_source = package / 'receipt-roundtrip-source'
        receipt_source.mkdir()
        for name in ('NativeReceiptQualification.csproj', 'Program.cs', 'ManagedDispatchWorker.cs', 'ManagedDispatchController.cs', 'ManagedAppPreparation.cs'):
            shutil.copyfile(receipt / name, receipt_source / name)
        for folder, name in (('shared/Library.Execution','ManagedDispatchChannel.cs'),
                             ('companion/Library.Companion','ManagedCandidateDispatchWorker.cs'),
                             ('server/Library.Api','ManagedCandidateDispatchController.cs')):
            shutil.copyfile(checkout / folder / name, receipt_source / name)
        payload = sorted(p for p in package.rglob('*') if p.is_file())
        manifest = {'scope': 'invented-only paired encodes and AVC proof; separate explicitly approved read-only AVC source proof and exact locally approved candidate-only invocation and retained-output read-only mismatch and DTS-duration diagnosis, separately approved abandoned opted-in DTS full read-only verification and completed normalized DTS final-path read-only inspection (neither terminal admission), separately approved recovered staging-only completion (never terminal admission), invented signed receipt quarantine roundtrip; never production',
                    'source_commit': commit, 'git_tree': tree, 'sdk': sdk_actual, 'sdk_roll_forward': 'disabled in disposable archive only',
                    'target': 'Windows x64 PowerShell 7 on .NET >=10 for main harness; self-contained win-x64 .NET 10 receipt console',
                    'receipt_runtime': frameworks,
                    'fixture': 'invented 4/20-second paired SDR, unspecified-color AVC, reviewed-PPS v2 and HEVC proofs, separate fixed small source and 1080p GPU optional editorial-clock fixtures and dual-digest local qualification runner and isolated self-contained win-x64 receipt roundtrip; no user media or native tools packaged',
                    'files': [{'path': p.relative_to(package).as_posix(), 'sha256': digest(p), 'bytes': p.stat().st_size} for p in payload]}
        (package / 'manifest.json').write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf-8')
        # Fixed ZIP timestamp and ordering; contents are independently hashed.
        temporary = base / basename
        with zipfile.ZipFile(temporary, 'w', compression=zipfile.ZIP_DEFLATED) as zipped:
            for p in sorted(package.rglob('*')):
                if p.is_file():
                    info = zipfile.ZipInfo(p.relative_to(package).as_posix(), date_time=(1980, 1, 1, 0, 0, 0))
                    info.compress_type = zipfile.ZIP_DEFLATED
                    zipped.writestr(info, p.read_bytes())
        with zipfile.ZipFile(temporary) as zipped:
            if zipped.testzip() is not None or set(zipped.namelist()) != {'manifest.json', *(f['path'] for f in manifest['files'])}:
                raise SystemExit('Archive validation failed.')
            for f in manifest['files']:
                data = zipped.read(f['path'])
                if len(data) != f['bytes'] or hashlib.sha256(data).hexdigest() != f['sha256']:
                    raise SystemExit(f'Manifest verification failed: {f["path"]}')
        with final.open('xb') as dst, temporary.open('rb') as src:
            shutil.copyfileobj(src, dst)
        with hashfile.open('x', encoding='ascii') as out:
            out.write(f'{digest(final)}  {basename}\n')
    print(f'Qualified packaging only (native tests not run): {basename}\ncommit={commit}\ntree={tree}\nsha256={digest(final)}')


if __name__ == '__main__':
    main()
