#!/usr/bin/env python3
"""Package exact tracked Windows managed-candidate app for invented-only qualification.

Builds four separate self-contained win-x64 applications, with the actual React
client bundled into the API. Does not install, launch, acquire media/tools, or
approve a generated invocation. The native test remains a separate gate.
"""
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


def hash_stream(stream):
    h = hashlib.sha256()
    for chunk in iter(lambda: stream.read(1024 * 1024), b''):
        h.update(chunk)
    return h.hexdigest()


def sha(path):
    with path.open('rb') as stream:
        return hash_stream(stream)


def verify_runtime(output, app, aspnet, single_file=False):
    if single_file:
        exe = output / (app + '.exe')
        if not exe.is_file() or not (10 * 1024**2 <= exe.stat().st_size <= 512 * 1024**2) or any(output.rglob('*.dll')):
            raise SystemExit(f'{app} must be a bounded self-contained single-file bundle without external DLLs.')
        with exe.open('rb') as stream:
            if stream.read(2) != b'MZ':
                raise SystemExit(f'{app} Windows bundle executable signature differs.')
        return {'bundle': 'self-contained win-x64, native libraries embedded for private extraction'}
    required = [app + '.exe', app + '.dll', app + '.runtimeconfig.json',
                'Library.Execution.dll', 'hostfxr.dll', 'hostpolicy.dll',
                'coreclr.dll', 'System.Private.CoreLib.dll']
    if aspnet:
        required += ['e_sqlite3.dll', 'Microsoft.AspNetCore.Hosting.dll']
    for name in required:
        if not (output / name).is_file():
            raise SystemExit(f'Missing {app} private runtime file: {name}')
    options = json.loads((output / (app + '.runtimeconfig.json')).read_text())['runtimeOptions']
    frameworks = {item['name']: item['version'] for item in options.get('includedFrameworks', [])}
    expected = {'Microsoft.NETCore.App', 'Microsoft.AspNetCore.App'} if aspnet else {'Microsoft.NETCore.App'}
    if ('framework' in options or 'frameworks' in options or set(frameworks) != expected or
            any(not re.fullmatch(r'10\.0\.\d+', version) for version in frameworks.values())):
        raise SystemExit(f'{app} does not carry the required private .NET 10 runtime.')
    return frameworks


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--expected-commit', required=True)
    parser.add_argument('--expected-tree')
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--release-version', help='Paired preview bundle version for installed ordinary qualification')
    parser.add_argument('--release-manifest-sha256', help='Paired exact preview release manifest SHA-256')
    args = parser.parse_args()
    if not re.fullmatch(r'[0-9a-f]{40}', args.expected_commit):
        parser.error('Exact 40-character source commit required.')
    if (args.release_version is None) != (args.release_manifest_sha256 is None):
        parser.error('Paired release version and exact manifest SHA-256 are both required.')
    if args.release_version is not None and (
            not re.fullmatch(r'[0-9]+\.[0-9]+\.[0-9]+-preview\.[0-9]+', args.release_version) or
            not re.fullmatch(r'[0-9a-f]{64}', args.release_manifest_sha256) or set(args.release_manifest_sha256) == {'0'}):
        parser.error('Exact preview release version and nonzero lowercase manifest SHA-256 required.')
    root = Path(__file__).resolve().parents[2]
    commit, tree = git(root, 'rev-parse', 'HEAD'), git(root, 'rev-parse', 'HEAD^{tree}')
    if commit != args.expected_commit or (args.expected_tree and tree != args.expected_tree):
        raise SystemExit('Exact source commit/tree differs.')
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    name = f'Library-managed-candidate-qualification-win-x64-{commit[:12]}.zip'
    final, checksum = output / name, output / (name + '.sha256')
    if final.exists() or checksum.exists():
        raise SystemExit('Refusing to overwrite a qualification package.')
    env = dict(os.environ, CI='true', DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false')
    with tempfile.TemporaryDirectory(prefix='library-managed-candidate-package-') as work:
        temp = Path(work)
        checkout = temp / 'source'
        checkout.mkdir()
        raw = run(['git', 'archive', '--format=tar', commit], root, capture_output=True).stdout
        with tarfile.open(fileobj=io.BytesIO(raw)) as archive:
            archive.extractall(checkout, filter='data')
        sdk_config = checkout / 'global.json'
        sdk = json.loads(sdk_config.read_text())
        sdk['sdk']['rollForward'] = 'disable'
        sdk_config.write_text(json.dumps(sdk) + '\n', encoding='utf-8')
        sdk_actual = run(['dotnet', '--version'], checkout, capture_output=True, text=True).stdout.strip()
        if sdk_actual != sdk['sdk']['version']:
            raise SystemExit('Exact pinned SDK required.')
        node = run(['node', '--version'], checkout, capture_output=True, text=True).stdout.strip()
        if not re.fullmatch(r'v24\.\d+\.\d+', node):
            raise SystemExit('Node 24 is required for the actual locked React bundle.')
        client = checkout / 'client'
        run(['npm', 'ci'], client, env=env)
        run(['npm', 'run', 'build'], client, env=env)
        package = temp / 'package'
        package.mkdir()
        provenance = temp / 'QualificationProvenance.cs'
        provenance.write_text(f'// Exact tracked package source.\ninternal static class QualificationProvenance {{\n'
                              f'    internal const string Commit = "{commit}";\n    internal const string Tree = "{tree}";\n'
                              f'    internal const string InstalledReleaseVersion = "{args.release_version or ""}";\n'
                              f'    internal const string InstalledReleaseManifestSha256 = "{args.release_manifest_sha256 or ""}";\n}}\n', encoding='utf-8')
        projects = [
            ('api', 'server/Library.Api/Library.Api.csproj', 'Library.Api', True),
            ('manager', 'deploy/Library.Manager/Library.Manager.csproj', 'Library.Manager', False),
            ('companion', 'companion/Library.Companion/Library.Companion.csproj', 'Library.Companion', False),
            ('prep', 'tests/Library.NativeReceiptQualification/NativeReceiptQualification.csproj', 'NativeReceiptQualification', True),
        ]
        runtimes = {}
        for directory, project, app, aspnet in projects:
            destination = package / directory
            command = ['dotnet', 'publish', str(checkout / project), '-c', 'Release', '-r', 'win-x64',
                       '--self-contained', 'true', '-o', str(destination), '-m:1', '-nr:false', '-p:UseSharedCompilation=false']
            if args.release_version is not None:
                command.append('-p:Version=' + args.release_version)
            single_file = directory in {'manager', 'companion'}
            if single_file:
                command += ['-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=false']
            if directory == 'prep':
                command.append('-p:QualificationProvenanceFile=' + str(provenance))
            run(command, checkout, env=env)
            runtimes[app] = verify_runtime(destination, app, aspnet, single_file)
        # Publish the real built client, not a static qualification mock. The
        # API uses the package's own working/content root when launched.
        www = package / 'api' / 'wwwroot'
        if www.exists():
            if any(www.iterdir()):
                raise SystemExit('Unexpected pre-existing API static assets.')
            www.rmdir()
        shutil.copytree(client / 'dist', www)
        if not (www / 'index.html').is_file() or not any((www / 'assets').glob('*.js')):
            raise SystemExit('Actual built React static assets missing.')
        shutil.copyfile(checkout / 'LICENSE', package / 'LICENSE-Library.txt')
        for script_name in ('README.md', 'qualify-managed-app.ps1', 'qualify-managed-recovery-refusal.ps1', 'qualify-installed-review-access.ps1', 'qualify-catalog-promotion.ps1'):
            shutil.copyfile(checkout / 'tests/Library.ManagedCandidateQualification' / script_name, package / script_name)
        # Optional generated-only actual Chrome actor; copy the sole pure-JS
        # automation dependency from this exact locked npm ci. No browser
        # binary, user profile, credentials, or network interceptor bundled.
        browser = package / 'browser'
        browser.mkdir()
        shutil.copyfile(checkout / 'tests/Library.ManagedCandidateQualification/qualify-installed-rendered.cjs',
                        browser / 'qualify-installed-rendered.cjs')
        core = client / 'node_modules' / 'playwright-core'
        lock = json.loads((client / 'package-lock.json').read_text(encoding='utf-8'))
        if json.loads((core / 'package.json').read_text(encoding='utf-8'))['version'] != lock['packages']['node_modules/playwright-core']['version']:
            raise SystemExit('Exact locked browser actor dependency differs.')
        if any(p.is_symlink() for p in core.rglob('*')):
            raise SystemExit('Browser actor dependency symlinks refused.')
        shutil.copytree(core, browser / 'node_modules' / 'playwright-core')
        shutil.copyfile(provenance, package / 'QualificationProvenance.cs')
        files = []
        for path in sorted(package.rglob('*')):
            if path.is_symlink():
                raise SystemExit('Package symlinks are not permitted.')
            if path.is_file():
                files.append({'path': path.relative_to(package).as_posix(), 'sha256': sha(path), 'bytes': path.stat().st_size})
        if len({f['path'].casefold() for f in files}) != len(files):
            raise SystemExit('Windows case-colliding package paths are not permitted.')
        manifest = {'scope': 'invented-only managed native candidate qualification plus separately admin-reviewed isolated staging recovery and refusal qualification; never install or use production media/catalog',
                    'source_commit': commit, 'git_tree': tree, 'sdk': sdk_actual, 'node': node,
                    'installed_release_version': args.release_version,
                    'installed_release_manifest_sha256': args.release_manifest_sha256,
                    'target': 'disposable Windows x64 self-contained .NET 10',
                    'private_runtimes': runtimes, 'files': files}
        (package / 'manifest.json').write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf-8')
        archive_path = temp / name
        with zipfile.ZipFile(archive_path, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
            for path in sorted(package.rglob('*')):
                if path.is_file():
                    info = zipfile.ZipInfo(path.relative_to(package).as_posix(), date_time=(1980, 1, 1, 0, 0, 0))
                    info.compress_type = zipfile.ZIP_DEFLATED
                    with path.open('rb') as src, archive.open(info, 'w', force_zip64=True) as dst:
                        shutil.copyfileobj(src, dst, 1024 * 1024)
        with zipfile.ZipFile(archive_path) as archive:
            if len(archive.namelist()) != len(files) + 1 or set(archive.namelist()) != {'manifest.json', *(f['path'] for f in files)}:
                raise SystemExit('Unexpected archive file list.')
            for f in files:
                with archive.open(f['path']) as stream:
                    if archive.getinfo(f['path']).file_size != f['bytes'] or hash_stream(stream) != f['sha256']:
                        raise SystemExit(f'Manifest verification failed: {f["path"]}')
        with final.open('xb') as dst, archive_path.open('rb') as src:
            shutil.copyfileobj(src, dst, 1024 * 1024)
        with checksum.open('x', encoding='ascii') as dst:
            dst.write(f'{sha(final)}  {name}\n')
    print(f'Packaging only (no Windows installation or native run): {name}\ncommit={commit}\ntree={tree}\nsha256={sha(final)}')


if __name__ == '__main__':
    main()
