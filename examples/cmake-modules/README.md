# Pitstop CMake modules

Open this directory in Pitstop and trust the workspace. In **Targets**, choose **Configure**, select Ninja's default Debug build type, and point the C and C++ fields at the installed LLVM-MinGW compilers. Pitstop supplies the Ninja generator in manual mode.

Build and run **CMake: cmake_demo** to print `CMake demo: 43`. **CMake: cmake_alternate** uses the same sources with a different definition and prints `CMake demo: 44`. Select either context while editing `shared.cpp`. The file also contains a small allocation example and a `nullptr` inspection example.

After the first build, inspect `demo.arithmetic` in the Modules view. Its primary interface re-exports an interface partition. A separate implementation unit uses a generated header and imports an internal partition. Place a breakpoint on the `printf` in `main.cpp` to inspect the result with LLDB.

From a terminal with the reference LLVM-MinGW tools on `PATH`, use either `debug-23` or `debug-26`. If CMake needs the compiler selected explicitly, set `CC` and `CXX` locally to the installed compiler executables first.

```text
cmake --preset debug-23
cmake --build --preset debug-23
```
