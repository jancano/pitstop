set_project("pitstop-module-analysis-contexts")
set_languages("cxx23")
set_policy("build.c++.modules", true)
set_policy("network.mode", "private")

target("first")
    set_kind("static")
    add_files("first.cppm", {public = true})

target("second")
    set_kind("static")
    add_files("second.cppm", {public = true})

target("alpha")
    set_kind("binary")
    add_deps("first")
    add_defines("PITSTOP_FIRST")
    add_files("shared.cpp")

target("beta")
    set_kind("binary")
    add_deps("second")
    add_files("shared.cpp")
