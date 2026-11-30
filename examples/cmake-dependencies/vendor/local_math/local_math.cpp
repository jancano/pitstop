#if defined(_WIN32) && defined(__MINGW32__)
__declspec(dllexport)
#endif
int package_value() {
    return 29;
}
