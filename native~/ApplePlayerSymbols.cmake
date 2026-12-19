if(profile MATCHES "^(RelWithDebInfo|Debug)$")
  execute_process(COMMAND xcrun dsymutil "${plugin}" RESULT_VARIABLE result)
elseif(profile MATCHES "^(Release|MinSizeRel)$")
  # Shipping players carry no local symbols. Keep externally visible
  # Reinterop entry points.
  execute_process(COMMAND xcrun strip -x "${plugin}" RESULT_VARIABLE result)
else()
  return()
endif()
if(NOT result EQUAL 0)
  message(FATAL_ERROR "Failed to process ${profile} symbols for ${plugin}")
endif()
