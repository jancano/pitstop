module insights;
import :detail;
int module_cost() { thread_local int count = 0; return ++count + internal_cost(); }
