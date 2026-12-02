#ifndef WebUi_h
#define WebUi_h

#include <Arduino.h>

// Configuration page of the device on port 80 (WiFi network and access point).
// Requests are handled from LoopMandatoryRoutines, in the same task as the rest of the library.
void StartWebServer();
void HandleWebServer();

#endif
