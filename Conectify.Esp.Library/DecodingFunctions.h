#ifndef DecodingFunctions_h
#define DecodingFunctions_h

#include <Arduino.h>
#include "BaseDevice.h"
#include "Sensors.h"
#include <ArduinoJson.h>
#if defined (ARDUINO_ARCH_ESP8266)
#include "ESP8266WiFi.h"
#elif defined(ESP32)
#include "WiFi.h"
#else
#error Architecture unrecognized by this code.
#endif
#include "ConstantsDeclarations.h"

typedef void (*CommandHandlerFunc)(const String &commandId, const String &commandText, float commandValue, const String &commandTextParam, uint64_t timeCreated);
typedef void (*ValueHandlerFunc)(String source, float value, String stringValue, String unit);

void RegisterBaseDevice(BaseDevice &baseDevice);

void RegisterSensor(Sensor &sensor, BaseDevice &baseDevice);
void RegisterActuator(Actuator &actuator, BaseDevice &baseDevice);

void decodeIncomingJson(const String &incomingJson,
    CommandHandlerFunc handleCommand,
    ValueHandlerFunc handleValues,
    Actuator* actuators,
    byte actuatorsLength
);

// Server time in unix milliseconds, false when the server did not answer
bool RequestTime(const BaseDevice &baseDevice, uint64_t &serverTimeMs);
#endif
