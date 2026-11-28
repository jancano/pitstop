module;
#include "legacy.hpp"

export module phase.evidence;
export import :surface;

export namespace phase_api {
    struct Record { int value; };
    int read(Record);
    int total();
}

namespace phase_api {
    int hidden() { return legacy_value(); }
}

export {
    int overload(int value) { return value; }
    int overload(double value) { return static_cast<int>(value); }
    constexpr int marker = 17;
    using Count = unsigned;
}
