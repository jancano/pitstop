module;
#include "legacy.hpp"

export module phase.standalone;

#if PITSTOP_HEADER_WIDE
export using Size = long long;
#else
export using Size = int;
#endif
