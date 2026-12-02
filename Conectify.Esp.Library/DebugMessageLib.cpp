#include <Arduino.h>
#include "DebugMessageLib.h"
#include "GlobalVariables.h"

bool IsDebugEnabled()
{
    return GetGlobalVariables()->baseDevice.debugMessage;
}

void PrintDebugMessage(const String &message)
{
    Serial.println(message);
}

void PrintDebugMessage(const char *message)
{
    Serial.println(message);
}

const char *DebugSecret(const char *secret)
{
#if DEBUG_PRINT_SECRETS
    return secret;
#else
    return "*****";
#endif
}
