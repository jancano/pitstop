set_project("pitstop-performance-insights")
set_languages("cxx23")
set_policy("build.c++.modules", true)

target("performance-modules")
    set_kind("static")
    add_files("insights.cppm", "partition.cppm", {public = true})
    add_files("detail.cppm", "implementation.cpp")

target("performance-app")
    set_kind("binary")
    add_deps("performance-modules")
    add_files("semantic.cpp", "library.cpp", "consumer.cpp", "shared.cpp", "coroutine.cpp", "std-import.cpp")
    add_defines("INSIGHTS_VALUE=1")

target("other-context")
    set_kind("static")
    add_files("shared.cpp")
    add_defines("INSIGHTS_VALUE=0")
