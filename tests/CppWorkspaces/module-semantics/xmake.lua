set_project("pitstop-module-semantics")
set_policy("build.c++.modules", true)
set_policy("network.mode", "private")

option("cxx26")
    set_default(false)
option_end()

if has_config("cxx26") then
    set_languages("cxx26")
else
    set_languages("cxx23")
end

target("evidence")
    set_kind("static")
    add_files("evidence.cppm", "surface.cppm", "standalone.cppm", {public = true})
    add_files("internal.cppm", "read.cpp", "total.cpp")
    add_defines("PITSTOP_EXTRA=1")

target("consumer")
    set_kind("binary")
    add_deps("evidence")
    add_files("consumer.cpp", "unimported.cpp")
