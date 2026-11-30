# CMake standard-library modules

Open this folder in Pitstop, trust it, then configure with the C++ compiler from LLVM-MinGW 23.1.6. The example uses Ninja and the experimental `import std` opt-in for CMake 4.3.1. Build `library_demo` to generate its standard-library module artifacts. **Modules** then shows `std` and `std.compat`. Open their API to inspect verified exports such as `std::vector` and `puts`.

The `import_completion` target has standard-library modules available. Try completing `std::vec` in `completion.cpp` before adding an import. The `traditional` target uses the same compiler with named standard-library modules disabled. It builds with the usual `<vector>` include.
