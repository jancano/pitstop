add_library(LocalSettings::Settings INTERFACE IMPORTED)
set_target_properties(LocalSettings::Settings PROPERTIES
    INTERFACE_COMPILE_DEFINITIONS "LOCAL_SETTINGS_VALUE=12")
