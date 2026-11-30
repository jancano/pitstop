module;
#include "build_value.h"

module demo.arithmetic;

extern "C" int adjustment(void);

int answer() {
    return base_value() + adjustment() + build_standard >= 63 ? 42 : 0;
}
