#ifndef EEPRomHandler_h
#define EEPRomHandler_h

#include <Arduino.h>
#include "BaseDevice.h"
#include "Sensors.h"

// Persistent configuration.
// ESP32: NVS (Preferences), one key per value, so the stored data does not depend on the layout of BaseDevice.
// ESP8266: versioned record in the emulated EEPROM.
// Data written by older library versions is migrated on the first start.

void SaveBaseDevice(const BaseDevice &baseDevice);
// Sets GetGlobalVariables()->initialized according to whether a configuration was found
void ReadBaseDevice(BaseDevice &device);

// IDs are stored together with a hash of the declaration (sensor name + value name, actuator name),
// so an ID stays with its sensor when the declarations in a sketch are reordered.
void SaveSensorIDs(Sensor *sensorArray, byte sensorArraySize);
void SaveActuatorIDs(Actuator *actuatorArray, byte actuatorArraySize);
void LoadSensors(Sensor *sensorArray, byte sensorArraySize);
void LoadActuators(Actuator *actuatorArray, byte actuatorArraySize);

void ClearStorage();
#endif
