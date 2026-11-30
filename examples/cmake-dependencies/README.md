# CMake dependencies without network access

This C++17 project uses a local package configuration through `find_package` and a checked-in source directory through `FetchContent`. It also generates a translation unit during the build. Open the directory in Pitstop, configure a Ninja Debug or Release tree, and build and run `dependency_demo` to print `Local dependencies: 42`.

With Ninja and your compiler available, the equivalent terminal workflow is:

```text
cmake --preset debug
cmake --build --preset debug
```

The evaluated target dependencies include the shared `local_math` library. The imported `LocalSettings::Settings` target contributes a compile definition. The package configuration does not declare a package-manager identity or version.
