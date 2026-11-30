#!/usr/bin/env python3
"""Verify a Pitstop binary's shared analysis over stdio or measure a scalable module scope."""

import argparse
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time


HERE = Path(__file__).resolve().parent


def load(name):
    spec = importlib.util.spec_from_file_location(name, HERE / (name + '.py'))
    module = importlib.util.module_from_spec(spec)
    sys.dont_write_bytecode = True
    spec.loader.exec_module(module)
    return module


def wait_for_module_result(client, tool, key, started, timeout):
    until = time.perf_counter() + timeout
    result = {}
    while time.perf_counter() < until:
        result = client.call(tool, name='scale.m0', limit=1)
        if key in result:
            return result, round(time.perf_counter() - started, 3)
        time.sleep(.25)
    return result, None


def module_startup_stages(client, started, timeout):
    graph, graph_time = wait_for_module_result(client, 'module_workspace', 'modules', started, timeout)
    semantics, semantics_time = (wait_for_module_result(client, 'module_semantics', 'generation', started, timeout)
                                 if graph_time is not None else ({}, None))
    return {'startupToDependencyGraph': graph_time, 'dependencyGraphComplete': graph.get('complete'),
            'dependencyGraphStatus': graph.get('status'), 'startupToSavedModuleSemantics': semantics_time,
            'savedModuleStatus': semantics.get('status'), 'sampleDirectivesComplete': semantics.get('directivesComplete')}


def inspect(args, root, log, timings):
    workspace = root / 'fixture'
    if args.scale:
        load('module-scale').generate(workspace, args.scale, 1, 0, 'independent')
        files = [f'm{index}.cppm' for index in range(min(args.scale, args.sample))]
        for name in files:
            with (workspace / name).open('a', encoding='utf-8') as source:
                source.write(f'export inline int* buffer_{Path(name).stem}() {{ return new int(9); }}\n')
    else:
        shutil.copytree(HERE.parent / 'tests/CppWorkspaces/performance-insights', workspace)
        files = ['semantic.cpp', 'library.cpp', 'partition.cppm', 'implementation.cpp', 'std-import.cpp']
        contents = (workspace / 'library.cpp').read_text()
        (workspace / 'cancel.cpp').write_text(contents.replace('library_operations', 'cancellation_operations')
            .replace('unrelated', 'cancellation_fixture'), encoding='utf-8')
        with (workspace / 'semantic.cpp').open('a', encoding='utf-8') as source:
            source.write('\nnamespace declared_fixture {\nint allocate(int n) { auto* p = new int(n); int v = *p; delete p; return v; }\n'
                         'int allocate(double n) { return static_cast<int>(n); }\n'
                         'int caller() { return allocate(1) + allocate(2.0); }\n}\n')
        metadata = workspace / '.pitstop'
        metadata.mkdir()
        (metadata / 'performance-models.json').write_text(json.dumps({'schemaVersion': 1, 'models': [
            {'function': 'declared_fixture::allocate', 'signature': 'int (int)', 'effect': 'allocation',
             'description': 'The fixture declares a possible allocation effect for this overload.'}]}), encoding='utf-8')
    project = workspace / 'xmake.lua'
    lua = project.read_text().replace('cxx23', f'cxx{args.standard}')
    if not args.scale:
        lua = lua.replace('"library.cpp"', '"library.cpp", "cancel.cpp"')
    project.write_text(lua, encoding='utf-8')
    timings['moduleCount'] = args.scale if args.scale else 3
    bin_dir = args.llvm / 'bin'
    env = dict(os.environ, PITSTOP_XMAKE=str(args.xmake), PITSTOP_LLVM_BIN=str(bin_dir),
               PITSTOP_CLANGD=str(bin_dir / 'clangd.exe'), PITSTOP_CLANG_SCAN_DEPS=str(bin_dir / 'clang-scan-deps.exe'),
               XMAKE_STATS='false', XMAKE_COLORTERM='nocolor', PATH=f'{bin_dir}{os.pathsep}{os.environ["PATH"]}')
    steps = [('configure', ['f', '-m', 'debug', '-p', 'mingw', '--toolchain=llvm', f'--mingw={args.llvm}',
                            f'--sdk={args.llvm}', '--require=no', '-y'])]
    if not args.scale:
        steps += [('build', ['build', '-j', '2']), ('run', ['run', 'performance-app'])]
    for step, options in steps:
        started = time.perf_counter()
        subprocess.run([str(args.xmake), *options], cwd=workspace, env=env, stdout=log, stderr=log, timeout=180, check=True)
        timings[step] = round(time.perf_counter() - started, 3)
    tracked = {p: p.read_bytes() for p in workspace.iterdir() if p.is_file()}
    timings['workspaceFiles'] = len(tracked) - 1
    state = root / 'state'
    state.mkdir()
    (state / 'trust.json').write_text(json.dumps({'version': 1, 'trusted': [str(workspace)]}), encoding='utf-8')
    client_type = load('alpha-package-smoke').Client
    start = time.perf_counter()
    client = client_type(args.pitstop, workspace, state, log, env)
    try:
        client.send('initialize', {'protocolVersion': '2025-11-25', 'capabilities': {},
                                   'clientInfo': {'name': 'pitstop-performance-smoke', 'version': '1'}})
        timings['startupToMcp'] = round(time.perf_counter() - start, 3)
        client.send('notifications/initialized', {}, request=False)
        tool = 'cpp_performance_insights'
        catalog = client.call(tool, catalog=True)
        if 'Allocation' not in catalog['categories']:
            raise RuntimeError('The binary did not advertise the performance catalog')
        while time.perf_counter() - start < 240:
            baseline = client.call(tool)
            if baseline.get('findings') == []:
                break
            time.sleep(.2)
        else:
            raise RuntimeError('The performance workspace never became ready')
        timings['startupToTrustedContext'] = round(time.perf_counter() - start, 3)
        if args.startup_stages:
            timings.update(module_startup_stages(client, start, args.stage_timeout))
        measurements = {}
        timings['measuredFiles'] = measurements
        for name in files:
            for _ in range(5):
                started = time.perf_counter()
                first = client.call(tool, file=name, analyze=True, limit=100)
                elapsed = round(time.perf_counter() - started, 4)
                if first.get('status') == 'Ready':
                    break
                if first.get('status') in {'Failed', 'Limited', 'Unavailable'}:
                    break
                time.sleep(.1)
            if first.get('status') != 'Ready':
                timings['failedAnalysis'] = {'source': name, 'status': first.get('status'), 'detail': first.get('detail')}
                if args.scale:
                    graph, _ = wait_for_module_result(client, 'module_workspace', 'modules', start, 5)
                    timings['dependencyGraphStatus'] = graph.get('status')
                    timings['dependencyGraphComplete'] = graph.get('complete')
                raise RuntimeError(f'{name} did not produce usable evidence: {first.get("status")} {first.get("detail")}')
            required = {'clang.new'} if args.scale else {
                'semantic.cpp': {'clang.new', 'clang.new.placement', 'clang.move.construct', 'clang.copy.construct'},
                'library.cpp': {'std.shared.factory', 'std.contiguous.growth'},
                'partition.cppm': {'clang.new'},
            }.get(name, set())
            seen = {finding['id'] for finding in first['findings']}
            if not required.issubset(seen):
                raise RuntimeError(f'{name} missed compiler evidence {required - seen}')
            for _ in range(3):
                started = time.perf_counter()
                warm = client.call(tool, file=name, analyze=True, limit=100)
                warm_elapsed = round(time.perf_counter() - started, 4)
                if warm.get('status') == 'Ready' and {item['generation'] for item in first.get('findings', [])} == {item['generation'] for item in warm['findings']}:
                    break
                first = warm
            else:
                raise RuntimeError(f'{name} did not reuse a stable workspace snapshot')
            measurements[name] = {'analysisSeconds': elapsed, 'cachedSeconds': warm_elapsed, 'findingsReturned': len(warm['findings'])}
        refused = client.call(tool, file='../outside.cpp', analyze=True)
        if 'findings' in refused:
            raise RuntimeError('The read-only tool analyzed a path outside the workspace')
        if not args.scale:
            modeled = client.call(tool, file='semantic.cpp', evidence='DeclaredLibraryModel', analyze=True)['findings']
            if len(modeled) != 1 or modeled[0].get('signature') != 'int (int)' or modeled[0].get('function') != 'declared_fixture::caller':
                raise RuntimeError('The declared model did not match exactly one resolved overload')
            timings['declaredModelMatches'] = len(modeled)
            client.number += 1
            request_id = client.number
            client.process.stdin.write(json.dumps({'jsonrpc': '2.0', 'id': request_id, 'method': 'tools/call',
                'params': {'name': tool, 'arguments': {'file': 'cancel.cpp', 'analyze': True}}}) + '\n')
            client.process.stdin.flush()
            time.sleep(.25)
            start_cancel = time.perf_counter()
            client.send('notifications/cancelled', {'requestId': request_id, 'reason': 'portable cancellation probe'}, request=False)
            if client.call(tool, file='cancel.cpp')['findings']:
                raise RuntimeError('The canceled request published findings')
            timings['canceledRequestNextQuerySeconds'] = round(time.perf_counter() - start_cancel, 3)
    finally:
        start = time.perf_counter()
        client.close()
        timings['shutdownSeconds'] = round(time.perf_counter() - start, 3)
    if any(p.read_bytes() != contents for p, contents in tracked.items()):
        raise RuntimeError('A read-only performance tool changed its project inputs')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--pitstop', type=Path, required=True)
    parser.add_argument('--llvm', type=Path, required=True)
    parser.add_argument('--xmake', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--standard', type=int, choices=[23, 26], default=23)
    parser.add_argument('--scale', type=int, choices=[0, 10, 100, 500, 1000], default=0)
    parser.add_argument('--sample', type=int, choices=range(1, 81), default=10, metavar='1–80')
    parser.add_argument('--startup-stages', action='store_true', help='wait for the dependency graph and saved module semantics before sampling performance')
    parser.add_argument('--stage-timeout', type=float, default=300, help='maximum seconds to wait for each optional startup stage')
    args = parser.parse_args()
    if (args.startup_stages and not args.scale) or args.stage_timeout <= 0:
        parser.error('use --startup-stages with --scale and a positive stage timeout')
    args.pitstop, args.llvm, args.xmake = (path.resolve(strict=True) for path in (args.pitstop, args.llvm, args.xmake))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    report = {}
    try:
        with tempfile.TemporaryDirectory(prefix='pitstop-performance-') as path, args.output.with_suffix('.log').open('w', encoding='utf-8') as log:
            inspect(args, Path(path), log, report)
    finally:
        print(json.dumps(report, indent=2), flush=True)
        args.output.write_text(json.dumps(report, indent=2), encoding='utf-8')


if __name__ == '__main__':
    main()
