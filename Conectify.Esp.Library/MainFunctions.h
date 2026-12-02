#ifndef MainFunctions_h
#define MainFunctions_h

#include <Arduino.h>
#include "Sensors.h"
#include "BaseDevice.h"
#include "TickTimer.h"
#include "GlobalVariables.h"
#include "Value.h"

void StartupMandatoryRoutine(int psensorArrSize, int pactuatorArrSize, void(*SensorsDeclarations)());
void LoopMandatoryRoutines();
bool IsWiFi();
void SetSoftwareId(String id);
bool IsUpdateIdSet();
bool SendViaWebSocket(String message);

void SetWatchDog(Value valuesArray[], int valuesLength);

// False when a sensor stopped getting values, the activity check then answers "broken"
bool IsDeviceHealthy();
// Connect to WiFi now when it is not connected, instead of waiting for the WiFi timer
void RequestWifiReconnect();
// Check the update server now, instead of waiting for the next periodic check
void RequestUpdateCheck();
#endif
