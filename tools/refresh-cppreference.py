"""Prepare a candidate hover index when the cppreference HTML book has a newer release."""

import argparse
import gzip
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
from tempfile import TemporaryDirectory
from urllib.parse import urlsplit
from urllib.request import Request, urlopen


UPSTREAM = 'PeterFeicht/cppreference-doc'
RESOURCE = Path(__file__).resolve().parent.parent / 'src/Pitstop.App/CSharp'
INDEX = 'CppReference.tsv.gz'
MANIFEST = 'CppReference.source.json'
MAX_ARCHIVE = 96 * 1024 * 1024
MAX_METADATA = 512 * 1024
MAX_COMPRESSED_INDEX = 1024 * 1024
MAX_INDEX = 6 * 1024 * 1024
INDEX_REVISION = 2
REQUIRED = {
    ('<utility>', 'std::move'): 'cpp/utility/move',
    ('<algorithm>', 'std::move'): 'cpp/algorithm/move',
    ('<vector>', 'std::vector::reserve'): 'cpp/container/vector/reserve',
    ('<vector>', 'std::vector::push_back'): 'cpp/container/vector/push_back',
}


def get(url):
    request = Request(url, headers={'User-Agent': 'Pitstop-cppreference-index'})
    response = urlopen(request, timeout=45)
    destination = urlsplit(response.geturl())
    allowed = {'api.github.com', 'github.com', 'release-assets.githubusercontent.com', 'objects.githubusercontent.com'}
    if destination.scheme != 'https' or destination.hostname not in allowed:
        response.close()
        raise ValueError('upstream redirected outside GitHub release hosting')
    return response


def select_book(release, current_tag, current_revision=INDEX_REVISION):
    tag = release['tag_name']
    if not re.fullmatch(r'v[0-9]{8}', tag) or release['draft'] or release['prerelease']:
        raise ValueError('the upstream release does not match the stable HTML book format')
    if tag < current_tag or tag == current_tag and current_revision >= INDEX_REVISION:
        return None
    filename = f'html-book-{tag[1:]}.zip'
    url = f'https://github.com/{UPSTREAM}/releases/download/{tag}/{filename}'
    assets = [asset for asset in release['assets'] if asset['name'] == filename]
    if len(assets) != 1 or assets[0]['browser_download_url'] != url or not 0 < assets[0]['size'] <= MAX_ARCHIVE:
        raise ValueError(f'{tag} has no supported HTML book ZIP')
    return tag, assets[0]


def download(asset, archive):
    sha = hashlib.sha256()
    length = 0
    with get(asset['browser_download_url']) as source, archive.open('wb') as file:
        while chunk := source.read(1024 * 1024):
            length += len(chunk)
            if length > asset['size']:
                raise ValueError('the download exceeds the published asset size')
            sha.update(chunk)
            file.write(chunk)
    digest = sha.hexdigest()
    if length != asset['size'] or asset.get('digest') not in (None, '', f'sha256:{digest}'):
        raise ValueError('the HTML book download does not match the upstream size or digest')
    return digest


def inspect_index(path):
    if path.stat().st_size > MAX_COMPRESSED_INDEX:
        raise ValueError('the compressed index exceeds the supported size')
    with gzip.open(path, 'rb') as file:
        contents = file.read(MAX_INDEX + 1)
    if len(contents) > MAX_INDEX:
        raise ValueError('the generated index exceeds the supported size')
    entries = {}
    summaries = 0
    overloads = 0
    for line in contents.decode('utf-8').splitlines():
        header, symbol, article, summary, *extra = line.split('\t', 4)
        key = (header, symbol)
        if key in entries:
            raise ValueError(f'duplicate index entry: {key}')
        variants = json.loads(extra[0]) if extra else []
        if extra and (len(extra[0]) > 54_000 or not 2 <= len(variants) <= 32 or len({item[0] for item in variants}) < 2
                      or len({(item[0], item[1]) for item in variants}) != len(variants)
                      or not any(item[2] for item in variants)
                      or any(not 0 < number <= 99 or not 0 < len(declaration) <= 768 or len(prose) > 800
                             or any(ord(char) < 32 or 127 <= ord(char) <= 159 for char in declaration + prose)
                             for number, declaration, prose in variants)):
            raise ValueError(f'invalid overload declarations: {key}')
        entries[key] = article, bool(summary), variants
        summaries += bool(summary)
        overloads += bool(variants)
    if any(entries.get(key, ())[:2] != (article, True) for key, article in REQUIRED.items()):
        raise ValueError('the generated index is missing a reference article used by hover tests')
    push_back = entries[('<vector>', 'std::vector::push_back')][2]
    if {number for number, _, prose in push_back if prose} != {1, 2}:
        raise ValueError('the generated index is missing the two documented vector overloads')
    return len(entries), summaries, overloads


def refresh(output, local_archive=None):
    current = json.loads((RESOURCE / MANIFEST).read_text(encoding='utf-8'))
    if hashlib.sha256((RESOURCE / INDEX).read_bytes()).hexdigest() != current['index_sha256']:
        raise ValueError('the bundled index does not match its source manifest')
    with TemporaryDirectory(prefix='pitstop-cppreference-') as work:
        archive, index = Path(work) / 'book.zip', Path(work) / INDEX
        if local_archive is not None:
            archive, tag = local_archive, current['tag']
            if archive.stat().st_size > MAX_ARCHIVE:
                raise ValueError('the local archive exceeds the supported size')
            with archive.open('rb') as file:
                archive_sha = hashlib.file_digest(file, 'sha256').hexdigest()
            if archive_sha != current['archive_sha256']:
                raise ValueError('the local archive does not match the bundled book')
        else:
            with get(f'https://api.github.com/repos/{UPSTREAM}/releases/latest') as response:
                metadata = response.read(MAX_METADATA + 1)
            if len(metadata) > MAX_METADATA:
                raise ValueError('the release metadata exceeds the supported size')
            selected = select_book(json.loads(metadata), current['tag'], current.get('revision', 1))
            if selected is None:
                print(f"The bundled {current['tag']} index is current.")
                return
            tag, asset = selected
            archive_sha = download(asset, archive)
        subprocess.run([sys.executable, str(Path(__file__).with_name('import-cppreference.py')), str(archive), str(index)],
                       check=True, timeout=150)
        entries, summaries, overloads = inspect_index(index)
        if (entries * 10 < current['entries'] * 9 or summaries * 10 < current['summaries'] * 9
                or overloads * 10 < current.get('overloads', 0) * 9):
            raise ValueError('the new archive would discard more than 10% of the index')
        data = index.read_bytes()
        manifest = {'tag': tag, 'revision': INDEX_REVISION, 'archive_sha256': archive_sha, 'index_sha256': hashlib.sha256(data).hexdigest(),
                    'entries': entries, 'summaries': summaries, 'overloads': overloads}
        output.mkdir(parents=True, exist_ok=True)
        (output / INDEX).write_bytes(data)
        (output / MANIFEST).write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf-8', newline='\n')
    print(f'Prepared {tag} revision {INDEX_REVISION} with {entries} entries, {summaries} summaries and {overloads} overload groups.')


if __name__ == '__main__':
    arguments = argparse.ArgumentParser(description=__doc__)
    arguments.add_argument('output_dir', type=Path)
    arguments.add_argument('--archive', type=Path, help='regenerate the bundled book from a local ZIP with its recorded digest')
    args = arguments.parse_args()
    refresh(args.output_dir, args.archive)
