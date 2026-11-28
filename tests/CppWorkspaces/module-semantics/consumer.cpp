#include "legacy.hpp"
import phase.evidence;
import phase.evidence;

int main() {
    return phase_api::read(phase_api::Record{5}) + phase_api::twice(3)
        + phase_api::total() + overload(1.0) + legacy_value() == 47 ? 0 : 1;
}
