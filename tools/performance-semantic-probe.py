#!/usr/bin/env python3
"""Capture Clang's real performance-analysis evidence on Pitstop's native fixture."""

import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import time


def run(command, folder, log, env):
    started = time.perf_counter()
    with log.open('wb') as output, log.with_suffix(log.suffix + '.stderr').open('wb') as errors:
        result = subprocess.run(command, cwd=folder, env=env, stdout=output, stderr=errors, timeout=180, check=False)
    return {'exit': result.returncode, 'seconds': round(time.perf_counter() - started, 3), 'bytes': log.stat().st_size}


def take_evidence(tree, source):
    kinds = {
        'CXXConstructExpr', 'CXXTemporaryObjectExpr', 'CXXNewExpr', 'CXXDeleteExpr', 'CXXOperatorCallExpr',
        'CXXMemberCallExpr', 'CallExpr', 'MaterializeTemporaryExpr', 'CXXBindTemporaryExpr', 'ImplicitCastExpr',
        'ReturnStmt', 'VarDecl', 'ParmVarDecl', 'LambdaExpr', 'CoroutineBodyStmt', 'CXXDynamicCastExpr',
    }
    facts = []

    def walk(node, inherited):
        locations = [node.get('loc', {}), node.get('range', {}).get('begin', {})]
        filename = next((location['file'] for location in locations if 'file' in location), inherited)
        location = locations[0] or locations[1]
        if filename and Path(filename).name == source.name and 'includedFrom' not in location and node.get('kind') in kinds:
            position = location.get('offset', -1)
            if 0 <= position < len(source.bytes):
                keys = ('kind', 'id', 'name', 'type', 'valueCategory', 'castKind', 'ctorType', 'constructionKind',
                        'nrvo', 'storageClass', 'tls', 'storageDuration', 'extendingDecl', 'isPlacement', 'isArray',
                        'operatorNewDecl', 'operatorDeleteDecl', 'range')
                fact = {key: node[key] for key in keys if key in node}
                fact['line'] = source.bytes.count(b'\n', 0, position) + 1
                fact['children'] = [child.get('kind') for child in node.get('inner', [])]
                facts.append(fact)
        for child in node.get('inner', []):
            filename = walk(child, filename)
        return filename

    walk(tree, None)
    return facts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--llvm', required=True, type=Path)
    parser.add_argument('--xmake', required=True, type=Path)
    parser.add_argument('--output', required=True, type=Path)
    parser.add_argument('--standard', type=int, choices=(23, 26), default=23)
    parser.add_argument('--keep-ast', action='store_true')
    args = parser.parse_args()
    output = args.output.resolve()
    output.mkdir()
    fixture = output / 'fixture'
    shutil.copytree(Path(__file__).resolve().parents[1] / 'tests/CppWorkspaces/performance-insights', fixture)
    project = fixture / 'xmake.lua'
    project.write_text(project.read_text().replace('cxx23', f'cxx{args.standard}'))
    llvm = args.llvm.resolve()
    xmake = str(args.xmake.resolve())
    bin_dir = llvm / 'bin'
    clang = str(bin_dir / 'clang++.exe')
    tidy = str(bin_dir / 'clang-tidy.exe')
    env = dict(os.environ, PATH=f'{bin_dir}{os.pathsep}{os.environ["PATH"]}', XMAKE_STATS='false', XMAKE_COLORTERM='nocolor')
    timings = {}

    def measure(name, *command, required=True):
        result = run(command, fixture, output / name, env)
        timings[name] = result
        print(name, result, flush=True)
        if required and result['exit']:
            raise SystemExit(f'Probe {name} failed. See {output / name}.stderr')
        return result

    measure('clang-version', clang, '--version')
    measure('tidy-checks', tidy, '--list-checks', '--checks=-*,performance-*,bugprone-use-after-move')
    measure('analyzer-checkers', str(bin_dir / 'clang-23.exe'), '-cc1', '-analyzer-checker-help', required=False)
    measure('configure', xmake, 'f', '-m', 'debug', '-p', 'mingw', '--toolchain=llvm', f'--mingw={llvm}', f'--sdk={llvm}', '--require=no', '-y')
    measure('build', xmake, 'build', '-j', '2')
    measure('run', xmake, 'run', 'performance-app')
    measure('compile-database', xmake, 'project', '-k', 'compile_commands', '.')
    database = json.loads((fixture / 'compile_commands.json').read_text(encoding='utf-8'))
    names = ('semantic.cpp', 'library.cpp', 'partition.cppm', 'implementation.cpp', 'shared.cpp', 'coroutine.cpp', 'std-import.cpp')
    for index, row in enumerate(database):
        source = Path(row['file'])
        if source.name not in names:
            continue
        source = (fixture / source).resolve()
        arguments = iter(row['arguments'][1:])
        flags = []
        for flag in arguments:
            if flag == '-o':
                next(arguments)
            elif flag not in ('-c', '--precompile') and not flag.startswith('-fmodule-output=') and (flag.startswith('-') or (fixture / flag).resolve() != source):
                flags.append(flag)
        name = f'{index}-{source.name}'
        measure(f'{name}.ast.json', clang, '--no-default-config', '-stdlib=libc++', *flags, '-fno-implicit-modules', '-fno-implicit-module-maps',
                '-fsyntax-only', '-Xclang', '-ast-dump=json', '--', str(source))
        ast = output / f'{name}.ast.json'
        document = type('Source', (), {'name': source.name, 'bytes': source.read_bytes()})
        (output / f'{name}.evidence.json').write_text(json.dumps(take_evidence(json.loads(ast.read_bytes()), document), indent=2))
        if not args.keep_ast:
            ast.unlink()
        if source.name == 'semantic.cpp':
            measure('clang-tidy-diagnostics', tidy, str(source), '--checks=-*,performance-*,bugprone-use-after-move',
                    '--', *flags, required=False)
            measure('optimization-remarks', clang, '--no-default-config', '-stdlib=libc++', *flags, '-O2', '-Rpass=.*',
                    '-S', '-emit-llvm', '-o', os.devnull, '--', str(source), required=False)
        if source.name == 'shared.cpp' and '-DINSIGHTS_VALUE=1' in flags:
            for level in (0, 2):
                measure(f'shared-O{level}.ll', clang, '--no-default-config', '-stdlib=libc++', *flags,
                        f'-O{level}', '-S', '-emit-llvm', '-o', '-', '--', str(source))
    (output / 'timings.json').write_text(json.dumps(timings, indent=2))


if __name__ == '__main__':
    main()
