export module insights:public_api;
export int partition_cost() { auto* value = new int(4); int result = *value; delete value; return result; }
