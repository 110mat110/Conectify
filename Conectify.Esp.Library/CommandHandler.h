#ifndef CommandHandler_h
#define CommandHandler_h

#include <Arduino.h>

// timeCreated: server time of the command (unix ms), 0 when unknown (web page, USB)
void HandleCommand(const String &commandId, const String &commandText, float commandValue, const String &commandTextParameter, uint64_t timeCreated = 0);
#endif
