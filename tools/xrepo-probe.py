import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import time

base = Path(sys.argv[3]).resolve()
base.mkdir(parents=True, exist_ok=True)
root = base / 'run'
root.mkdir(exist_ok=True)
project, repo = root / 'work', root / 'repo'
project.mkdir(exist_ok=True)
(repo / 'packages' / 'p' / 'pitstop-probe').mkdir(parents=True, exist_ok=True)
(repo / 'packages' / 'p' / 'pitstop-probe-base').mkdir(parents=True, exist_ok=True)
(root / 'binary').mkdir(exist_ok=True)
(repo / 'packages' / 'p' / 'pitstop-probe-base' / 'xmake.lua').write_text("""
package("pitstop-probe-base")
    set_kind("library", {headeronly = true})
    on_install(function (package)
        io.writefile(path.join(package:installdir("include"), "pitstop_probe_base.hpp"), "#define PITSTOP_BASE_VALUE 7")
    end)
package_end()
""", encoding='utf-8')
(repo / 'packages' / 'p' / 'pitstop-probe' / 'xmake.lua').write_text("""
package("pitstop-probe")
    set_kind("library", {headeronly = true})
    set_description("Pitstop fixture header")
    set_license("MIT")
    set_homepage("https://example.com/pitstop-probe")
    add_deps("pitstop-probe-base")
    add_configs("extra", {description = "Use the alternate fixture value", default = false, type = "boolean"})
    on_install(function (package)
        io.writefile(path.join(package:installdir("include"), "pitstop_probe.hpp"),
                     package:config("extra") and "#include <pitstop_probe_base.hpp>\\n#define PITSTOP_PROBE_VALUE PITSTOP_BASE_VALUE" or "#define PITSTOP_PROBE_VALUE 4")
    end)
package_end()
""", encoding='utf-8')
(project / 'xmake.lua').write_text("""
set_project("pitstop_probe_consumer")
set_languages("cxx23")
set_policy("network.mode", "private")
add_requires("pitstop-probe", {configs = {extra = true}})
target("consumer")
    set_kind("binary")
    add_files("main.cpp")
    add_packages("pitstop-probe")
target_end()
""", encoding='utf-8')
(project / 'main.cpp').write_text('#include <pitstop_probe.hpp>\nstatic_assert(PITSTOP_PROBE_VALUE == 7);\nint main() {}\n', encoding='utf-8')
xmake, llvm = map(str, map(lambda path: Path(path).resolve(), sys.argv[1:3]))
env = dict(os.environ, XMAKE_GLOBALDIR=str(root / 'global'), XMAKE_TMPDIR=str(root / 'tmp'),
           XMAKE_PKG_INSTALLDIR=str(root / 'packages'), XMAKE_MAIN_REPO=repo.as_posix(),
           XMAKE_BINARY_REPO=(root / 'binary').as_posix(), XMAKE_STATS='false',
           XMAKE_COLORTERM='nocolor', PATH=str(Path(llvm) / 'bin') + os.pathsep + os.environ['PATH'])
result = {}
seconds = {}

def run(label, args, cwd=root):
    start = time.monotonic()
    try:
        done = subprocess.run([xmake, *args], cwd=cwd, env=env, capture_output=True, text=True, encoding='utf-8',
                              errors='replace', timeout=45)
        result[label] = done.returncode
        if label == 'xrepo-env':
            raw = 'Environment values omitted. This command prints the environment.\n'
        else:
            raw = (done.stdout + done.stderr).replace(str(root), '<probe>').replace(root.as_posix(), '<probe>')
        (base / (label + '.txt')).write_text(raw, encoding='utf-8')
        print(f'{label}: {done.returncode}', flush=True)
    except subprocess.TimeoutExpired:
        result[label] = 'timeout'
        print(f'{label}: timeout', flush=True)
    finally:
        seconds[label] = round(time.monotonic() - start, 3)
def xrepo(label, *args):
    run(label, ['lua', 'private.xrepo', *args])

pkg = 'pitstop-probe'
xrepo('xrepo-version', '--version')
xrepo('xrepo-add-repo', 'add-repo', 'fixture', repo.as_posix())
xrepo('xrepo-list-repo', 'list-repo')
xrepo('xrepo-search', 'search', pkg)
xrepo('xrepo-info', 'info', pkg)
xrepo('xrepo-info-json', 'info', '--format=json', pkg)
xrepo('xrepo-graph', 'info', '--depgraph', '--format=json', pkg)
xrepo('xrepo-list', 'list')
run('project-config', ['f', '-p', 'mingw', '--toolchain=llvm', f'--mingw={llvm}', f'--sdk={llvm}', '--require=no', '-y'], project)
for name, args in {'repo-list': ['repo', '--list'], 'project-search': ['require','--search',pkg],
                   'project-info': ['require','--info','--format=json',pkg],
                   'project-graph': ['require','--depgraph','--format=json',pkg],
                   'declared-graph': ['require','--depgraph','--format=json'],
                   'project-require': ['require','-y'], 'project-list': ['require','--list'],
                   'project-upgrade': ['require','--upgrade','-y'], 'project-build': ['build','-y']}.items():
    run(name, args, project)
xrepo('xrepo-install', 'install', '-y', '-p', 'mingw', pkg)
xrepo('xrepo-fetch', 'fetch', '--json', '-p', 'mingw', pkg)
xrepo('xrepo-scan', 'scan', pkg)
xrepo('xrepo-env', 'env', '--show')
xrepo('xrepo-rm-repo', 'rm-repo', 'fixture')
run('project-repo-update', ['repo', '--update', '-y'], project)

module_recipe = repo / 'packages' / 'p' / 'pitstop-probe-module'
module_project = root / 'module-consumer'
module_recipe.mkdir(parents=True, exist_ok=True)
module_project.mkdir(exist_ok=True)
(module_recipe / 'xmake.lua').write_text(r'''
package("pitstop-probe-module")
    set_kind("library", {headeronly = true})
    set_description("A fixture exporting a named C++ module")
    on_install(function (package)
        local destination = path.join(package:installdir("modules"), "answer")
        io.writefile(path.join(destination, "answer.cppm"), "export module pitstop.probe;\nexport constexpr int answer() { return 7; }")
        io.writefile(path.join(destination, "answer.meta-info"), [[{"file":"answer/answer.cppm","name":"pitstop.probe"}]])
    end)
package_end()
''', encoding='utf-8')
(module_project / 'xmake.lua').write_text('''
set_languages("cxx23")
set_policy("network.mode", "private")
set_policy("build.c++.modules", true)
add_requires("xmake-repo@pitstop-probe-module", {alias = "pitstop-probe-module"})
target("consumer")
    set_kind("binary")
    add_files("main.cpp")
    add_packages("pitstop-probe-module")
target_end()
''', encoding='utf-8')
(module_project / 'main.cpp').write_text('import pitstop.probe;\nstatic_assert(answer() == 7);\nint main() {}\n', encoding='utf-8')
run('module-config', ['f', '-p', 'mingw', '--toolchain=llvm', f'--mingw={llvm}', f'--sdk={llvm}', '--require=no', '-y'], module_project)
run('module-restore', ['require', '-y'], module_project)
run('module-build', ['build', '-y'], module_project)
(base / 'results.json').write_text(json.dumps(result, indent=2) + '\n', encoding='utf-8')
(base / 'durations.json').write_text(json.dumps(seconds, indent=2) + '\n', encoding='utf-8')
failures = [label for label, code in result.items() if label != 'xrepo-list' and code != 0]
if failures or result.get('xrepo-list') in (0, 'timeout'):
    raise RuntimeError(f'Unexpected reference tool results. See results.json ({", ".join(failures)})')
project_graph = json.loads((base / 'declared-graph.txt').read_text(encoding='utf-8'))
if project_graph['root_packages'] != [pkg] or not any(
        node['name'] == pkg and 'pitstop-probe-base' in node['deps'] for node in project_graph['packages']):
    raise RuntimeError('Xmake did not report the fixture dependency graph')
if len(sys.argv) > 4:
    smoke_spec = importlib.util.spec_from_file_location('alpha_smoke', Path(__file__).with_name('alpha-package-smoke.py'))
    smoke = importlib.util.module_from_spec(smoke_spec)
    sys.dont_write_bytecode = True
    smoke_spec.loader.exec_module(smoke)
    from tempfile import TemporaryDirectory
    catalog_size = int(os.environ.get('PITSTOP_XREPO_PROBE_CATALOG_SIZE', '0'))
    for index in range(catalog_size):
        entry = repo / 'packages' / 'p' / f'pitstop-benchmark-{index:05}'
        entry.mkdir(parents=True, exist_ok=True)
        (entry / 'xmake.lua').write_text('-- Catalog timing entry. Do not evaluate.\n', encoding='utf-8')
    env['PITSTOP_XMAKE'] = xmake
    env['PITSTOP_CLANG_SCAN_DEPS'] = str(Path(llvm) / 'bin' / 'clang-scan-deps.exe')
    with TemporaryDirectory(prefix='pitstop-xrepo-mcp-') as state_dir:
        state = Path(state_dir)
        (state / 'trust.json').write_text(json.dumps({'version': 1, 'trusted': [str(project), str(module_project)]}), encoding='utf-8')
        with (state / 'stderr.txt').open('w', encoding='utf-8') as errors:
            client = smoke.Client(Path(sys.argv[4]).resolve(), project, state, errors, env)
            try:
                client.send('initialize', {'protocolVersion': '2025-11-25', 'capabilities': {},
                                           'clientInfo': {'name': 'pitstop-xrepo-probe', 'version': '1'}})
                client.send('notifications/initialized', {}, request=False)
                until = time.monotonic() + 120
                while time.monotonic() < until:
                    declarations = client.call('native_packages')
                    if 'packages' in declarations:
                        break
                    time.sleep(0.25)
                else:
                    raise TimeoutError(f'The native package workspace did not evaluate: {declarations.get("status")}')
                if not any(pkg in target['packages'] for target in declarations['targets']):
                    raise RuntimeError('The evaluated target did not report the fixture binding')
                if not any(row['name'] == pkg for row in declarations['packages']):
                    raise RuntimeError('The evaluated project did not report the fixture declaration')
                start = time.monotonic()
                candidates = client.call('native_packages', operation='catalog', query=pkg)
                seconds['mcp-catalog'] = round(time.monotonic() - start, 3)
                if not any(row['name'] == pkg for row in candidates.get('packages', [])):
                    raise RuntimeError('The Xrepo catalog did not include the fixture')
                if catalog_size:
                    start = time.monotonic()
                    last_page = client.call('native_packages', operation='catalog', query='pitstop-benchmark-',
                                            offset=catalog_size - 1, limit=1)
                    seconds['mcp-catalog-last-page'] = round(time.monotonic() - start, 3)
                    if [row['name'] for row in last_page.get('packages', [])] != [f'pitstop-benchmark-{catalog_size - 1:05}']:
                        raise RuntimeError('Catalog paging did not reach the final timing entry')
                installed = client.call('native_packages', operation='installed')
                if not any(row['name'] == pkg and row['target'] == 'consumer' for row in installed.get('packages', [])):
                    raise RuntimeError('The evaluated consumer did not report the installed package')
                sources = client.call('native_packages', operation='sources')
                if not any(row['name'] == 'xmake-repo' and row['local'] for row in sources.get('sources', [])):
                    raise RuntimeError('The catalog did not report the configured local repository')
                start = time.monotonic()
                restored = client.call('native_package_restore')
                seconds['mcp-restore'] = round(time.monotonic() - start, 3)
                if restored.get('status') != 'completed':
                    raise RuntimeError('Xmake did not complete package restore over MCP')
                result['mcp'] = 0
                print('mcp: 0', flush=True)
                start = time.monotonic()
                client.call('open', path=str(module_project))
                until = time.monotonic() + 120
                while time.monotonic() < until:
                    modules = client.call('module_workspace', name='pitstop.probe')
                    provider = next((item for item in modules.get('modules', []) if item['name'] == 'pitstop.probe'), None)
                    if provider and (provider.get('package') or {}).get('name') == 'pitstop-probe-module':
                        break
                    time.sleep(0.25)
                else:
                    raise TimeoutError(f'The compiler-backed module did not report package ownership: {modules.get("status")}')
                seconds['mcp-module-refresh'] = round(time.monotonic() - start, 3)
                result['mcp-module'] = 0
                print('mcp-module: 0', flush=True)
            finally:
                client.close()
(base / 'results.json').write_text(json.dumps(result, indent=2) + '\n', encoding='utf-8')
(base / 'durations.json').write_text(json.dumps(seconds, indent=2) + '\n', encoding='utf-8')
