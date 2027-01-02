#!/usr/bin/env python3
"""Restore an exported SQLite catalog into a NEW offline directory; never alter source."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import sqlite3
import subprocess
import sys

BASE_TABLES = {'Titles', 'Editions', 'Assets', 'Copies', 'Jobs', 'History', 'Discs', 'Settings', 'Integrations'}

def sync_directory(path: Path):
    fd = os.open(path, os.O_RDONLY | getattr(os, 'O_DIRECTORY', 0))
    try:
        os.fsync(fd)
    finally:
        os.close(fd)

def write_report(path: Path, report):
    with path.open('x', encoding='utf-8') as file:
        file.write(json.dumps(report, indent=2) + '\n')
        file.flush()
        os.fsync(file.fileno())

def digest_file(path: Path):
    with path.open('rb') as stream:
        digest = hashlib.sha256()
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            digest.update(block)
        return digest.hexdigest()

def strict_json(data):
    def pairs(items):
        result = {}
        for key, value in items:
            if key in result:
                raise ValueError('Duplicate verifier JSON field.')
            result[key] = value
        return result
    return json.loads(data, object_pairs_hook=pairs)

def retained_verifier(release: Path, approved_sha: str):
    if not re.fullmatch(r'[a-f0-9]{64}', approved_sha or ''):
        raise ValueError('Independently approved exact retained release manifest SHA-256 required.')
    release = release.absolute()
    manifest_path = release / 'release.json'
    if release.is_symlink() or manifest_path.is_symlink() or not manifest_path.is_file() or manifest_path.stat().st_size > 1024 * 1024:
        raise ValueError('Exact retained release manifest required.')
    manifest_bytes = manifest_path.read_bytes()
    if hashlib.sha256(manifest_bytes).hexdigest() != approved_sha:
        raise ValueError('Retained release manifest SHA-256 differs.')
    manifest = strict_json(manifest_bytes)
    image = manifest.get('imageId')
    if (manifest.get('format') != 1 or manifest.get('catalogSchema') != 7 or manifest.get('protocol') != 1
        or manifest.get('deploymentProtocol') != 1 or manifest.get('mode') != 'catalog-only'
        or manifest.get('signed') is not False or not isinstance(image, str)
        or not re.fullmatch(r'sha256:[a-f0-9]{64}', image) or manifest.get('imageFile') != 'api-image.tar'):
        raise ValueError('Exact schema-seven retained local API image manifest required.')
    files = manifest.get('files')
    if not isinstance(files, list) or not 1 <= len(files) <= 4000:
        raise ValueError('Bounded retained manifest inventory required.')
    artifacts = [f for f in files if isinstance(f, dict) and f.get('path') == 'api-image.tar']
    if len(artifacts) != 1:
        raise ValueError('Exact API image artifact absent or duplicated.')
    artifact = artifacts[0]
    image_file = release / 'api-image.tar'
    if (image_file.is_symlink() or not image_file.is_file() or type(artifact.get('bytes')) is not int
        or image_file.stat().st_size != artifact['bytes'] or not re.fullmatch(r'[a-f0-9]{64}', artifact.get('sha256') or '')
        or digest_file(image_file) != artifact['sha256']):
        raise ValueError('Exact retained API image artifact differs.')
    def docker(args):
        result = subprocess.run(['docker', *args], shell=False, check=False, capture_output=True, timeout=120)
        if result.returncode != 0 or len(result.stdout) > 4096:
            raise ValueError('Fixed retained catalog verifier refused; no restore authorization.')
        return result.stdout
    if docker(['image', 'inspect', '--format', '{{.Id}}', image]).decode('ascii').strip() != image:
        raise ValueError('Exact retained verifier image is not already available locally.')
    def verify(path: Path):
        path = path.absolute()
        if path.is_symlink() or not path.is_file() or any(c in str(path) for c in (',', '"', '\r', '\n')):
            raise ValueError('Standalone restore verifier source path is unsupported.')
        # Only the exact standalone DB is bound, never its parent, an active
        # catalog, Docker socket, credentials or media. Local retained image,
        # fixed command, no pull/load/network and read-only root/mount.
        command = ['run','--pull','never','--rm','--network','none','--read-only',
            '--cap-drop','ALL','--security-opt','no-new-privileges:true','--tmpfs','/tmp']
        # Preserve read access to an operator-owned 0600 standalone export
        # on Linux without weakening its host permissions.
        if hasattr(os, 'getuid'):
            command.extend(['--user', f'{os.getuid()}:{os.getgid()}'])
        report = strict_json(docker([*command,'--mount',f'type=bind,src={path},dst=/source/catalog.db,readonly',
            image,'--deployment','unresolved-promotions','/source']))
        if (set(report) != {'schema','unresolvedPromotions','sha256','bytes'} or type(report['schema']) is not int
            or report['schema'] != 7 or type(report['unresolvedPromotions']) is not int or report['unresolvedPromotions'] != 0
            or type(report['bytes']) is not int or report['bytes'] != path.stat().st_size
            or report['sha256'] != digest_file(path)):
            raise ValueError('Exact standalone promotion history is unresolved, damaged or changed.')
        return report['sha256']
    return verify

def restore(source: Path, target: Path, verified_release=None, approved_manifest_sha=None):
    source = source.resolve(strict=True)
    if not source.is_file():
        raise ValueError('Backup must be a regular SQLite file.')
    # Do not consume a potentially incomplete backup of a live WAL database.
    if any(Path(str(source) + suffix).exists() for suffix in ('-wal','-shm','-journal')):
        raise ValueError('Use an exported standalone backup, not an active catalog with WAL files.')
    schema = Path(__file__).resolve().parents[1] / 'server/Library.Api/CatalogSchema.cs'
    version_match = re.search(r'const int Version\s*=\s*(\d+)', schema.read_text())
    supported = int(version_match.group(1))
    # Standalone export only: immutable read-only avoids creating WAL/SHM beside the source.
    # Caller must keep the exported backup immutable while this offline tool runs.
    with sqlite3.connect(source.as_uri() + '?mode=ro&immutable=1', uri=True) as src:
        src.execute('PRAGMA query_only=ON')
        if src.execute('PRAGMA integrity_check').fetchall() != [('ok',)]:
            raise ValueError('Source failed SQLite integrity_check.')
        version = src.execute('PRAGMA user_version').fetchone()[0]
        if version < 3 or version > supported:
            raise ValueError(f'Unsupported schema {version}; this checkout supports 3–{supported}.')
        tables = {r[0] for r in src.execute("SELECT name FROM sqlite_master WHERE type='table'")}
        required = set(BASE_TABLES)
        if version >= 4:
            required.update({'BackupSets', 'BackupPhysicalDiscs', 'BackupEvidence'})
        if version >= 6:
            required.update({'DerivedAssets', 'ProcessingLeases'})
        if version >= 7:
            required.update(('CatalogPromotions', 'CatalogPromotionNativeAdmissions'))
        if required - tables:
            raise ValueError('Missing required tables: ' + ', '.join(sorted(required - tables)))
        if src.execute('PRAGMA foreign_key_check').fetchall():
            raise ValueError('Source failed SQLite foreign_key_check.')
        verify = None
        source_sha = None
        if version >= 7:
            if verified_release is None or approved_manifest_sha is None:
                raise ValueError('Schema-seven restore requires the independently verified retained API image manifest.')
            verify = retained_verifier(verified_release, approved_manifest_sha)
            source_sha = verify(source)
        target = target.absolute()
        # mkdir without exist_ok is the only destination creation gate; refusal includes symlinks.
        target.mkdir(mode=0o700, parents=False, exist_ok=False)
        # Durable refusal marker must exist BEFORE any restored catalog can exist.
        # A crash/failure retains this marker; acknowledgement cannot bypass incomplete restore.
        report_path = target / 'restore-report.json'
        write_report(report_path, {'status': 'restore-incomplete', 'warning': 'Restore did not complete. Do not start this catalog; use a fresh target for another attempt.'})
        sync_directory(target)
        sync_directory(target.parent)
        destination = target / 'catalog.db'
        fd = os.open(destination, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
        os.close(fd)
        with sqlite3.connect(destination) as dst:
            src.backup(dst)
            if dst.execute('PRAGMA integrity_check').fetchall() != [('ok',)]:
                raise ValueError('Destination failed integrity check; retained for review, do not start service.')
            if dst.execute('PRAGMA user_version').fetchone()[0] != version:
                raise ValueError('Schema changed during restore; retained for review.')
            restored = {r[0] for r in dst.execute("SELECT name FROM sqlite_master WHERE type='table'")}
            if restored != tables:
                raise ValueError('Table set differs after restore; retained for review.')
            # Complete backup includes tables, indexes, immutable-history triggers and pending jobs.
            if src.execute("SELECT type,name,sql FROM sqlite_master ORDER BY type,name").fetchall() != dst.execute("SELECT type,name,sql FROM sqlite_master ORDER BY type,name").fetchall():
                raise ValueError('Schema/history protections differ after restore.')
        if verify is not None:
            verify(destination)
            if digest_file(source) != source_sha or any(Path(str(source)+suffix).exists() for suffix in ('-wal','-shm','-journal')):
                raise ValueError('Original standalone catalog changed; retained incomplete restore.')
        with destination.open('rb') as file:
            os.fsync(file.fileno())
        with destination.open('rb') as file:
            if hasattr(hashlib, 'file_digest'):
                checksum = hashlib.file_digest(file, 'sha256').hexdigest()
            else:
                digest = hashlib.sha256()
                for block in iter(lambda: file.read(1024 * 1024), b''):
                    digest.update(block)
                checksum = digest.hexdigest()
        report = {'schemaVersion': version, 'tableCount': len(tables), 'sha256': checksum, 'status': 'restored-offline', 'warning': 'Review roots, disable scheduling and reconcile pending jobs before starting. No media was restored or verified.'}
        # Only replace our own metadata marker after the catalog and report are durable.
        complete_path = target / '.restore-report.complete'
        write_report(complete_path, report)
        os.replace(complete_path, report_path)
        sync_directory(target)
        return report

if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('backup', type=Path)
    parser.add_argument('new_data_directory', type=Path)
    parser.add_argument('--verified-release',type=Path)
    parser.add_argument('--approved-manifest-sha256')
    args = parser.parse_args()
    try:
        print(json.dumps(restore(args.backup, args.new_data_directory,args.verified_release,args.approved_manifest_sha256), indent=2))
    except (OSError, ValueError, sqlite3.Error, subprocess.SubprocessError) as error:
        print(f'Restore refused/failed: {error}', file=sys.stderr)
        sys.exit(1)
