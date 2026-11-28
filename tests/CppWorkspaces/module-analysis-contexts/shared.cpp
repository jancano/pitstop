#if PITSTOP_FIRST
import context.first;
int main() { return shared_alpha(); }
#else
import context.second;
int main() { return shared_beta(); }
#endif
