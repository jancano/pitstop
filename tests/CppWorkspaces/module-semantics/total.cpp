module phase.evidence;
#if PITSTOP_EXTRA
import :internal;

int phase_api::total() { return detail_value(); }
#else
int phase_api::total() { return 24; }
#endif
