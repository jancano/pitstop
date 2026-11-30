"""Build the hover index from a cppreference offline HTML book ZIP and its Doxygen tags."""

from functools import lru_cache
from html.parser import HTMLParser
from pathlib import Path
import argparse
import gzip
import json
import re
import xml.etree.ElementTree as ET
from zipfile import ZipFile


HEADER = re.compile(r'Defined in header\s*<code><a [^>]*title="(?:cpp|c)/header/[^"<>]+"[^>]*>&lt;([\w.]+)&gt;')
ARTICLE = re.compile(r'(?:cpp|c)/[a-zA-Z0-9_./-]+')
SECTION = re.compile(r'<h[2-6][\s>]', re.IGNORECASE)
QUALIFIED_TAG_NAME = re.compile(r'([a-zA-Z_]\w*) \([^()]+\)')
FIRST_OVERLOAD = re.compile(r'<div class="t-li1">\s*<span class="t-li">1\)</span>(.*?)(?=</div>|<(?:ol|ul|table)\b)', re.DOTALL)
DECLARATIONS = re.compile(r'<table class="t-dcl-begin[^"]*">(.*?)</table>', re.DOTALL)
GROUP = re.compile(r'<tbody([^>]*)>(.*?)</tbody>', re.DOTALL)
ROW = re.compile(r'<tr class="([^"]*)"[^>]*>(.*?)</tr>', re.DOTALL)
CELL = re.compile(r'<td\b[^>]*>(.*?)</td>', re.DOTALL)
NOTE = re.compile(r'<div class="t-li1">\s*<span class="t-li">([1-9][0-9]?)\)</span>((?:(?!<div\b).)*?)</div>', re.DOTALL)
MAX_SUMMARY = 350
MAX_ARTICLE_SIZE = 2 * 1024 * 1024
MAX_TAG_SIZE = 12 * 1024 * 1024


class Prose(HTMLParser):
    """Read introductory paragraphs outside declaration tables and examples."""

    def __init__(self, text):
        super().__init__()
        self.tables = 0
        self.paragraph = None
        self.paragraphs = []
        self.feed(text)
        self.close()

    def handle_starttag(self, tag, attrs):
        if tag == 'table':
            self.tables += 1
        if tag == 'p' and self.tables == 0:
            self.paragraph = []
        if tag == 'br' and self.paragraph is not None:
            self.paragraph.append(' ')

    def handle_data(self, data):
        if self.paragraph is not None:
            self.paragraph.append(data.replace('\u200b', ''))

    def handle_endtag(self, tag):
        if tag == 'table':
            self.tables = max(0, self.tables - 1)
        if tag == 'p' and self.paragraph is not None:
            words = ' '.join(''.join(self.paragraph).split())
            if words:
                self.paragraphs.append(words)
            self.paragraph = None


def summary_of(introduction):
    overload = FIRST_OVERLOAD.search(introduction)
    if overload and not Prose(introduction[:overload.start()]).paragraphs:
        parts = ['First documented overload: ' + part for part in Prose(f'<p>{overload[1]}</p>').paragraphs]
    else:
        parts = Prose(introduction).paragraphs
    if not parts:
        return ''
    summary = parts[0]
    if len(parts) > 1 and not parts[1].endswith(':') and len(summary) + 1 + len(parts[1]) <= MAX_SUMMARY:
        summary += ' ' + parts[1]
    return shorten(summary)


def shorten(summary):
    if len(summary) > MAX_SUMMARY:
        boundary = summary.rfind('. ', 0, MAX_SUMMARY)
        if boundary >= 80:
            return summary[:boundary + 1]
        return summary[:MAX_SUMMARY].rsplit(' ', 1)[0].rstrip(',;:') + '…'
    return summary


def visible(fragment):
    parts = Prose('<p>' + re.sub(r'</?p\b[^>]*>', ' ', fragment) + '</p>').paragraphs
    return parts[0] if parts else ''


def numbered_overloads(introduction):
    table = DECLARATIONS.search(introduction)
    if table is None or DECLARATIONS.search(introduction, table.end()):
        return ()
    prose = {}
    for match in NOTE.finditer(introduction, table.end()):
        number, fragment = match.groups()
        summary = shorten(visible(fragment))
        if not summary or number in prose:
            return ()
        prose[number] = summary
    if not prose:
        return ()

    declarations = set()
    for attrs, group in GROUP.findall(table[1]):
        inherited = None
        for classes, row in ROW.findall(group):
            cells = CELL.findall(row)
            role = classes.split()
            if len(cells) < 2:
                if 't-dcl' in role:
                    return ()
                continue
            number = visible(cells[1])
            number = number[1:-1] if re.fullmatch(r'\([1-9][0-9]?\)', number) else None
            if 't-dcl-rev-aux' in role and 't-dcl-rev-num' in attrs:
                inherited = number
            if 't-dcl' in role:
                if not (number := number or inherited):
                    return ()
                declaration = visible(cells[0])
                if not declaration or len(declaration) > 768:
                    return ()
                declarations.add((int(number), declaration, prose.get(number, '')))
    if not 2 <= len({number for number, _, _ in declarations}) or len(declarations) > 32:
        return ()
    return tuple(sorted(declarations)) if any(summary for _, _, summary in declarations) else ()


def entries(book):
    @lru_cache(maxsize=None)
    def article(path):
        if not ARTICLE.fullmatch(path) or '..' in path.split('/'):
            return None
        try:
            entry = book.getinfo(f'reference/en/{path}.html')
        except KeyError:
            return None
        if entry.file_size > MAX_ARTICLE_SIZE:
            return None
        html = book.read(entry).decode('utf-8')
        _, _, content = html.partition('id="mw-content-text"')
        intro = SECTION.split(content, maxsplit=1)[0]
        return tuple(sorted(set(HEADER.findall(intro)))), summary_of(intro), numbered_overloads(intro)

    rows = {}
    tag_file = book.getinfo('cppreference-doxygen-local.tag.xml')
    if tag_file.file_size > MAX_TAG_SIZE:
        raise ValueError('the Doxygen index exceeds the supported size')
    for compound in ET.fromstring(book.read(tag_file)):
        owner = compound.findtext('name', '')
        if owner != 'std' and not owner.startswith('std::'):
            continue
        owner_headers, _, _ = article(compound.findtext('filename', '')) or ((), '', ())
        for member in compound.findall('member'):
            if member.get('kind') != 'function':
                continue
            name = member.findtext('name', '')
            if qualifier := QUALIFIED_TAG_NAME.fullmatch(name):
                name = qualifier[1]
            path = member.findtext('anchorfile', '').removeprefix('en/').removesuffix('.html')
            target = article(path)
            if not name or target is None:
                continue
            headers, summary, overloads = target
            for header in headers or owner_headers:
                key = (f'<{header}>', f'{owner}::{name}')
                rows.setdefault(key, set()).add((path, summary, overloads))

    for key, values in sorted(rows.items()):
        if len(values) == 1:
            path, summary, overloads = next(iter(values))
            base = (*key, path, summary)
            yield (*base, json.dumps(overloads, ensure_ascii=False, separators=(',', ':'))) if overloads else base


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('archive', type=Path, help='cppreference HTML book ZIP with the local Doxygen tag file')
    parser.add_argument('output', type=Path, help='output gzipped TSV')
    args = parser.parse_args()
    with ZipFile(args.archive) as book:
        rows = list(entries(book))
    if not rows:
        parser.error('the book did not produce any hover entries')
    with args.output.open('wb') as stream, gzip.GzipFile(filename='', fileobj=stream, mode='wb', mtime=0) as compressed:
        compressed.write(''.join('\t'.join(row) + '\n' for row in rows).encode('utf-8'))
    print(f'{len(rows)} entries, {sum(bool(row[3]) for row in rows)} with summaries, {sum(len(row) == 5 for row in rows)} with overloads')


if __name__ == '__main__':
    main()
