namespace Pitstop.Xmake;

internal static class XmakeScripts
{
    // show --target reports add_files declarations, which can contain globs. These are the evaluated paths.
    internal const string Membership = """
        import("core.base.json")
        import("core.project.config")
        import("core.project.project")

        function installed_packages(target)
            local installed = {}
            for _, pkg in ipairs(target:orderpkgs()) do
                local location = pkg:installdir()
                if pkg:enabled() and location and os.isdir(location) then
                    local module_root = path.join(location, "modules")
                    local modules = {}
                    for _, metafile in ipairs(os.files(path.join(module_root, "*", "*.meta-info"))) do
                        local info = try {function () return json.loadfile(metafile) end}
                        if info and type(info.file) == "string" and type(info.name) == "string" then
                            table.insert(modules, {name = info.name, path = path.join(module_root, info.file)})
                        end
                    end
                    local version = pkg:get("version")
                    table.insert(installed, {name = pkg:name(), requirement = pkg:requirestr(), version = type(version) == "string" and version or nil,
                                             directory = location, modules = json.mark_as_array(modules)})
                end
            end
            return json.mark_as_array(installed)
        end

        function package_locks()
            local result = {}
            local lock = project.requireslock()
            if os.isfile(lock) then
                local data = try {function () return io.load(lock) end}
                local entries = data and data[config.plat() .. "|" .. config.arch()]
                for key, entry in pairs(entries or {}) do
                    table.insert(result, {key = key, version = entry.version, branch = entry.branch,
                                          revision = entry.repo and entry.repo.commit})
                end
            end
            return json.mark_as_array(result)
        end

        function package_declarations()
            local result = {}
            local requires, extras = project.requires_str()
            for _, requirement in ipairs(requires or {}) do
                local spec, constraint = requirement:match("^(%S+)%s*(.-)%s*$")
                local repository, name = (spec or ""):match("^([%w_.+-]+)@([%w_.+-]+)$")
                name = name or (spec or ""):match("^([%w_.+-]+)$")
                if name then
                    local extra = extras and extras[requirement]
                    table.insert(result, {name = name, repository = repository, alias = extra and extra.alias,
                                          constraint = constraint ~= "" and constraint or nil})
                end
            end
            return json.mark_as_array(result)
        end

        function main(output)
            config.load()
            local declarations = package_declarations()
            local targets = {}
            for name, target in pairs(project.targets()) do
                local chains = {}
                for _, chain in ipairs(target:toolchains()) do
                    table.insert(chains, chain:name())
                end
                table.insert(targets, {
                    name = name,
                    sources = json.mark_as_array(target:sourcefiles() or {}),
                    headers = json.mark_as_array(target:headerfiles() or {}),
                    toolchains = json.mark_as_array(chains),
                    installed_packages = installed_packages(target)
                })
            end
            io.writefile(assert(output), json.encode({
                configuration_file = config.filepath(),
                toolchain = config.get("toolchain"),
                project_files = json.mark_as_array(project.allfiles()),
                package_declarations = declarations,
                package_lock_enabled = project.policy("package.requires_lock") == true,
                package_locks = package_locks(),
                targets = json.mark_as_array(targets)
            }))
        end
        """;

    // The project plugin loads config again. Prime the same process with require=no before invoking it.
    internal const string CompilationDatabase = """
        import("core.base.task")

        function main(output)
            assert(output)
            task.run("config", {require = "no", yes = true}, {loadonly = true})
            task.run("project", {kind = "compile_commands", lsp = "clangd", outputdir = output})
        end
        """;
}
