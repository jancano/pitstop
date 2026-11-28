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
MAX_INDEX = 6 * 1024 * 1024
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


def select_book(release, current_tag):
    tag = release['tag_name']
    if not re.fullmatch(r'v[0-9]{8}', tag) or release['draft'] or release['prerelease']:
        raise ValueError('the upstream release does not match the stable HTML book format')
    if tag <= current_tag:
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
    with gzip.open(path, 'rb') as file:
        contents = file.read(MAX_INDEX + 1)
    if len(contents) > MAX_INDEX:
        raise ValueError('the generated index exceeds the supported size')
    entries = {}
    summaries = 0
    for line in contents.decode('utf-8').splitlines():
        header, symbol, article, summary = line.split('\t', 3)
        key = (header, symbol)
        if key in entries:
            raise ValueError(f'duplicate index entry: {key}')
        entries[key] = article, bool(summary)
        summaries += bool(summary)
    if any(entries.get(key) != (article, True) for key, article in REQUIRED.items()):
        raise ValueError('the generated index is missing a reference article used by hover tests')
    return len(entries), summaries


def refresh(output):
    current = json.loads((RESOURCE / MANIFEST).read_text(encoding='utf-8'))
    if hashlib.sha256((RESOURCE / INDEX).read_bytes()).hexdigest() != current['index_sha256']:
        raise ValueError('the bundled index does not match its source manifest')
    with get(f'https://api.github.com/repos/{UPSTREAM}/releases/latest') as response:
        metadata = response.read(MAX_METADATA + 1)
    if len(metadata) > MAX_METADATA:
        raise ValueError('the release metadata exceeds the supported size')
    selected = select_book(json.loads(metadata), current['tag'])
    if selected is None:
        print(f"The bundled {current['tag']} index is current.")
        return

    tag, asset = selected
    with TemporaryDirectory(prefix='pitstop-cppreference-') as work:
        archive, index = Path(work) / 'book.zip', Path(work) / INDEX
        archive_sha = download(asset, archive)
        subprocess.run([sys.executable, str(Path(__file__).with_name('import-cppreference.py')), str(archive), str(index)],
                       check=True, timeout=150)
        entries, summaries = inspect_index(index)
        if entries * 10 < current['entries'] * 9 or summaries * 10 < current['summaries'] * 9:
            raise ValueError('the new archive would discard more than 10% of the index')
        data = index.read_bytes()
        manifest = {'tag': tag, 'revision': 1, 'archive_sha256': archive_sha, 'index_sha256': hashlib.sha256(data).hexdigest(),
                    'entries': entries, 'summaries': summaries}
        output.mkdir(parents=True, exist_ok=True)
        (output / INDEX).write_bytes(data)
        (output / MANIFEST).write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf-8', newline='\n')
    print(f'Prepared {tag} with {entries} entries and {summaries} summaries.')


if __name__ == '__main__':
    arguments = argparse.ArgumentParser(description=__doc__)
    arguments.add_argument('output_dir', type=Path)
    refresh(arguments.parse_args().output_dir)
