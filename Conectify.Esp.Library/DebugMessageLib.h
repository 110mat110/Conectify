#ifndef DebugMessageLib_h
#define DebugMessageLib_h

#include <Arduino.h>

// SECURITY: while 1, the WiFi password is written to the debug output (WiFi connection, loading the configuration).
// Set it to 0 once debugging is done.
#ifndef DEBUG_PRINT_SECRETS
#define DEBUG_PRINT_SECRETS 1
#endif

bool IsDebugEnabled();
void PrintDebugMessage(const String &message);
void PrintDebugMessage(const char *message);

// Returns the secret while DEBUG_PRINT_SECRETS is on, a placeholder otherwise
const char *DebugSecret(const char *secret);

// The message is evaluated only when debug messages are enabled,
// so building the text (String concatenation) costs nothing while they are disabled.
#define DebugMessage(message)            \
    do                                   \
    {                                    \
        if (IsDebugEnabled())            \
            PrintDebugMessage(message);  \
    } while (0)

#endif
