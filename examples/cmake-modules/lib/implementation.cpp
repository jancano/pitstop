module;
#include "build_value.h"

module demo.arithmetic;
import :detail;

extern "C" int adjustment(void);

int answer() {
    return base_value() + adjustment() + build_standard >= minimum_build_score() ? 42 : 0;
}
