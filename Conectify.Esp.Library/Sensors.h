#ifndef Sensors_h
#define Sensors_h

#include <Arduino.h>
#include "TickTimer.h"
#include "ConstantsDeclarations.h"

class  Sensor
{
private:
    String sensorName;
    String valueName;
    String valueUnit;
    String stringValue;
    float numericValue = 0;
    bool changed = false;
    unsigned long lastUpdateMs = 0;
    bool wasUpdated = false;
public:
    bool alwaysUpdateValue = false; //if true it will set changed in each set value
    // When true, the activity check reports "broken" once this sensor stops receiving values (see IsStale)
    bool checkActivity = true;
    char id[IdStringLength];
    bool isInitialized;
    Sensor(String sensorName, String valueName, String valueUnit);
    Sensor();
    void SetSensorName(String val);
    void SetId(String val);
    void SetValueName(String val);
    void SetValueUnit(String val);
    void SetStringValue(String val);
    void SetNumericValue(float val);
    String GetName();
    String GetValueName();
    String GetValueUnit();
    String GetStringValue();
    float GetNumericValue();
    String SerializeSensor(const char *deviceId);
    String SerializeValue(const Time &dateTime);
    void MarkAsRead();
    bool HasChanged();
    // True when the sensor got a value before, but none in the last maxAgeMs
    bool IsStale(unsigned long maxAgeMs);
};

class  Actuator
{
private:
    String actuatorName;
    Sensor* sensor = nullptr;
    void (*handleStringFunc)(String commandValue,String Unit) = nullptr;
    void (*handleNumericFunc)(float value, String Unit) = nullptr;
    bool changed = false;
public:
    String lastActionId;
    char id[IdStringLength];
    bool isInitialized;

    void SetActuatorValue(String stringValue,  String unit);
    void SetActuatorValue(float numericValue, String unit);

    String SerializeActuator(const char *deviceId);
    String SerializeResponse(const Time &dateTime);

    Actuator(Sensor* sensor, String ActuatorName);
    Actuator();

    String GetName();
    Sensor *GetSensor();
    bool HasChanged();
    bool IsSensorOfThis(const char *sensorId);
    void MarkAsRead();
    void RegisterFunctionForStringValue(
        void (*handleFunc)(String commandValue,String Unit)
        );
    void RegisterFunctionForNumericValue(
        void (*handleFunc)(float value, String Unit)
    );


};

#endif
