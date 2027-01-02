#!/usr/bin/env python3
"""Build an offline preview bundle. Developer/release-host tool, not an operator prerequisite.
No registry push, GitHub Release, signing, install or service startup is performed.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
from portable_image import require_portable_identity

ROOT = Path(__file__).resolve().parents[1]

def run(*args):
    subprocess.run(args, cwd=ROOT, check=True)

def sha(path):
    digest = hashlib.sha256()
    with path.open('rb') as file:
        for block in iter(lambda: file.read(1024 * 1024), b''):
            digest.update(block)
    return digest.hexdigest()

def build_recovery_workspace(output, version, dotnet):
    """Standalone Windows recovery components; never launch the apps.
    Keep the regular Docker image and multi-file manager/companion intact.
    """
    client = ROOT / 'client'
    node = subprocess.check_output(['node', '--version'], cwd=client, text=True).strip()
    if not re.fullmatch(r'v24\.\d+\.\d+', node):
        raise ValueError('Recovery Workspace requires the locked React build on Node 24.')
    subprocess.run(['npm', 'ci'], cwd=client, check=True)
    subprocess.run(['npm', 'run', 'build'], cwd=client, check=True)
    frontend = client / 'dist'
    if not (frontend / 'index.html').is_file() or not any((frontend / 'assets').glob('*.js')):
        raise ValueError('Actual Recovery Workspace React assets missing.')
    recovery = output / 'recovery-workspace'
    runtime = '10.0.13'
    cache = Path(os.environ.get('NUGET_PACKAGES', str(Path.home() / '.nuget/packages')))
    normal_runtime = cache / 'microsoft.netcore.app.runtime.win-x64' / runtime
    asp_runtime = cache / 'microsoft.aspnetcore.app.runtime.win-x64' / runtime

    def copy_notices(package, destination, prefix=''):
        for notice in ('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT'):
            # NuGet extraction may preserve package-supplied casing.
            matches = [p for p in package.iterdir() if p.name.lower() == notice.lower() and p.is_file()]
            if len(matches) != 1:
                raise ValueError('Exact private runtime notice missing: ' + notice)
            shutil.copy2(matches[0], destination / (prefix + notice))

    with tempfile.TemporaryDirectory(prefix='library-recovery-workspace-publish-') as directory:
        scratch = Path(directory)
        projects = [
            ('api', 'server/Library.Api', 'Library.Api'),
            ('manager', 'deploy/Library.Manager', 'Library.Manager'),
            ('companion', 'companion/Library.Companion', 'Library.Companion'),
        ]
        for target, project, app in projects:
            published = scratch / target
            run(dotnet, 'publish', project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
                '-p:Version=' + version, '-p:RuntimeFrameworkVersion=' + runtime,
                '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
                '-p:EnableCompressionInSingleFile=false', '-p:DebugType=None', '-p:DebugSymbols=false',
                '-p:PublishReadyToRun=false', '-p:UseSharedCompilation=false', '-m:1', '-nr:false',
                '-o', str(published))
            # All managed and native code must be bound by the single apphost
            # SHA in the approved plan; a loose DLL/deps/runtime sidecar is
            # not an acceptable alternative.
            exe = published / (app + '.exe')
            # ProjectReference to the Companion executable leaves this one
            # redundant build metadata file in Manager's publish scratch.
            # It is not Manager's runtimeconfig and is never delivered.
            referenced_runtimeconfig = published / 'Library.Companion.runtimeconfig.json' if target == 'manager' else None
            if (not exe.is_file() or not (10000000 <= exe.stat().st_size <= 512 * 1024**2)
                    or any(p.suffix.lower() in ('.dll', '.so', '.dylib') for p in published.rglob('*') if p.is_file())
                    or any(p.name.endswith(('.deps.json', '.runtimeconfig.json')) and p != referenced_runtimeconfig
                           for p in published.rglob('*') if p.is_file())
                    or any(p.is_symlink() for p in published.rglob('*'))
                    or any(p.suffix.lower() == '.exe' and p != exe for p in published.rglob('*') if p.is_file())):
                raise ValueError('Recovery Workspace app must be a private single-file apphost: ' + app)
            with exe.open('rb') as stream:
                if stream.read(2) != b'MZ':
                    raise ValueError('Recovery Workspace apphost is not a Windows executable: ' + app)
            # The pre-bundle runtime configuration verifies the runtime packed
            # into the apphost (single-file intentionally has no loose config).
            config = ROOT / project / 'bin/Release/net10.0/win-x64' / (app + '.runtimeconfig.json')
            options = json.loads(config.read_text())['runtimeOptions']
            frameworks = {f['name']: f['version'] for f in options.get('includedFrameworks', [])}
            expected = {'Microsoft.NETCore.App': runtime}
            if target == 'api':
                expected['Microsoft.AspNetCore.App'] = runtime
            if frameworks != expected:
                raise ValueError('Recovery Workspace private runtime version differs: ' + app)
            if referenced_runtimeconfig is not None and referenced_runtimeconfig.exists():
                referenced = json.loads(referenced_runtimeconfig.read_text())['runtimeOptions']
                if referenced != options:
                    raise ValueError('Unexpected referenced Companion build runtime configuration.')
            destination = recovery / target
            destination.mkdir(parents=True, exist_ok=False)
            shutil.copy2(exe, destination / exe.name)
            copy_notices(normal_runtime, destination)
            if target == 'api':
                copy_notices(asp_runtime, destination, 'ASPNET-')
                shutil.copy2(ROOT / project / 'appsettings.json', destination / 'appsettings.json')
                shutil.copytree(frontend, destination / 'wwwroot')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--version', required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--dotnet', default=os.environ.get('DOTNET', 'dotnet'))
    parser.add_argument('--skip-zip', action='store_true')
    args = parser.parse_args()
    if not re.fullmatch(r'\d+\.\d+\.\d+-preview\.\d+', args.version):
        parser.error('Only explicitly unsigned preview versions may be packaged by this workflow.')
    commit = subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip()
    tree = subprocess.check_output(['git', 'rev-parse', 'HEAD^{tree}'], cwd=ROOT, text=True).strip()
    if subprocess.check_output(['git', 'status', '--porcelain', '--untracked-files=all'], cwd=ROOT, text=True).strip():
        raise ValueError('Release packaging requires a clean tracked source checkout.')
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=False)
    image = 'library-local-preview:' + args.version
    run('docker', 'build', '--platform', 'linux/amd64', '--provenance=false', '--sbom=false', '--build-arg', 'LIBRARY_VERSION=' + args.version, '-t', image, '.')
    image_id = subprocess.check_output(['docker', 'image', 'inspect', '--format', '{{.Id}}', image], text=True).strip()
    run('docker', 'save', '--output', str(output / 'api-image.tar'), image_id)
    require_portable_identity(output / 'api-image.tar', image_id)
    for project, target in [('companion/Library.Companion', 'companion'), ('deploy/Library.Manager', 'manager')]:
        run(args.dotnet, 'publish', project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
            '-p:Version=' + args.version, '-p:RuntimeFrameworkVersion=10.0.13', '-p:PublishSingleFile=false', '-o', str(output / target))
        runtime = json.loads((output / target / ('Library.Companion.runtimeconfig.json' if target == 'companion' else 'Library.Manager.runtimeconfig.json')).read_text())
        if runtime['runtimeOptions']['includedFrameworks'][0]['version'] != '10.0.13':
            raise ValueError('Unexpected self-contained runtime version.')
        package = Path(os.environ.get('NUGET_PACKAGES', str(Path.home() / '.nuget/packages'))) / 'microsoft.netcore.app.runtime.win-x64/10.0.13'
        for notice in ['LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT']:
            shutil.copy2(package / notice, output / target / notice)
    build_recovery_workspace(output, args.version, args.dotnet)
    if (subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip() != commit
            or subprocess.check_output(['git', 'rev-parse', 'HEAD^{tree}'], cwd=ROOT, text=True).strip() != tree
            or subprocess.check_output(['git', 'status', '--porcelain', '--untracked-files=all'], cwd=ROOT, text=True).strip()):
        raise ValueError('Release source provenance changed during packaging.')
    source_url = 'https://github.com/sola-palantir/Library/blob/' + commit + '/'
    docs_url = source_url + 'docs/'
    readme = (ROOT / 'README.md').read_text(encoding='utf-8-sig').replace('](docs/deployment.md)', '](deployment.md)').replace('](docs/', '](' + docs_url)
    for file in ['CONTRIBUTING.md', 'CHANGELOG.md']:
        readme = readme.replace('](' + file + ')', '](' + source_url + file + ')')
    (output / 'README.md').write_text(readme, encoding='utf-8')
    guide = (ROOT / 'docs/deployment.md').read_text(encoding='utf-8-sig')
    for file in ['development.md', 'end-to-end-qualification.md', 'online-updates.md']:
        guide = guide.replace('](' + file + ')', '](' + docs_url + file + ')')
    (output / 'deployment.md').write_text(guide, encoding='utf-8')
    shutil.copy2(ROOT / 'LICENSE', output / 'LICENSE')
    (output / 'NOTICE.txt').write_text(
        'Unsigned Library preview. No Windows Authenticode signing identity or public redistribution approval is implied.\n'
        'The companion/manager include .NET 10.0.13; retain their LICENSE.TXT and THIRD-PARTY-NOTICES.TXT.\n'
        'The Linux API image includes distro FFmpeg and system package licensing metadata.\n'
        'Windows FFmpeg is not bundled or needed for catalog mode; production processing stays off.\n'
        'Recovery Workspace carries a separate local Windows API and private single-file apphosts; no automatic activation, catalog access or archive authority.\n'
        'Library-owned software is source-available under PolyForm Strict 1.0.0 (see LICENSE), to the extent of rights held by Micah Swarb.\n'
        'Third-party code, runtimes and tools retain their separate licenses. Public release publication remains gated.\n', encoding='utf-8')
    files = [{'path': p.relative_to(output).as_posix(), 'bytes': p.stat().st_size, 'sha256': sha(p)}
             for p in sorted(output.rglob('*')) if p.is_file()]
    manifest = dict(format=1, version=args.version, sourceCommit=commit, sourceTree=tree,
                    recoveryWorkspace="installed-staging-recovery-v1", protocol=1, deploymentProtocol=1, catalogSchema=6,
                    mode='catalog-only', windowsRuntimeVersion='10.0.13', imageId=image_id, imageFile='api-image.tar', signed=False, files=files)
    (output / 'release.json').write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf-8')
    manifest_hash = sha(output / 'release.json')
    (output.parent / (output.name + '.manifest.sha256')).write_text(manifest_hash + '  release.json\n', encoding='ascii')
    if not args.skip_zip:
        archive = Path(shutil.make_archive(str(output), 'zip', output))
        archive.with_suffix('.zip.sha256').write_text(sha(archive) + '  ' + archive.name + '\n', encoding='ascii')
    print(json.dumps({'bundle': str(output), 'version': args.version, 'manifestSha256': manifest_hash, 'imageId': image_id, 'signed': False}))

if __name__ == '__main__':
    main()
