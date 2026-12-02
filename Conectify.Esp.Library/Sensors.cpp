#include <Arduino.h>
#include "Sensors.h"
#include "TickTimer.h"
#include <ArduinoJson.h>
#include "DebugMessageLib.h"
#include "ConstantsDeclarations.h"

Sensor::Sensor(String sensorName, String valueName, String valueUnit)
{
    isInitialized = false;
    id[0] = '\0';
    this->sensorName = sensorName;
    this->valueName = valueName;
    this->valueUnit = valueUnit;
}
Sensor::Sensor()
{
    isInitialized = false;
    id[0] = '\0';
};
String Sensor::SerializeSensor(const char *deviceId)
{
    JsonDocument doc;
    doc[DTid] = isInitialized ? id : EmptyId;
    doc[DTtype] = SensorType;
    doc[DTSensorName] = sensorName;
    doc[DTSourceDeviceId] = deviceId;
    String json;
    serializeJson(doc, json);
    return json;
}
String Sensor::SerializeValue(const Time &dateTime)
{
    JsonDocument doc;
    doc[DTtype] = ValueType;
    doc[DTSourceId] = id;
    doc[DTtimeCreated] = dateTime.ToJSONString();
    doc[DTvalueName] = valueName;
    doc[DTstringValue] = stringValue;
    doc[DTnumericValue] = numericValue;
    doc[DTvalueUnit] = valueUnit;
    String json;
    serializeJson(doc, json);
    return json;
}

void Sensor::MarkAsRead()
{
    changed = false;
}
void Sensor::SetSensorName(String val) { sensorName = val; }
void Sensor::SetId(String val) { val.toCharArray(id, IdStringLength); }
void Sensor::SetValueName(String val) { valueName = val; }
void Sensor::SetValueUnit(String val) { valueUnit = val; }
String Sensor::GetName() { return sensorName; }
String Sensor::GetValueName() { return valueName; }
String Sensor::GetValueUnit() { return valueUnit; }
String Sensor::GetStringValue() { return stringValue; }
float Sensor::GetNumericValue() { return numericValue; }
void Sensor::SetStringValue(String val)
{
    lastUpdateMs = millis();
    wasUpdated = true;
    changed = changed || alwaysUpdateValue || val != stringValue;
    if (changed)
    {
        stringValue = val;
    }
}
void Sensor::SetNumericValue(float val)
{
    lastUpdateMs = millis();
    wasUpdated = true;
    changed = changed || alwaysUpdateValue || fabs(val - numericValue) > 0.05;
    if (changed)
    {
        numericValue = val;
    }
}

bool Sensor::HasChanged()
{
    return changed;
}

bool Sensor::IsStale(unsigned long maxAgeMs)
{
    return wasUpdated && millis() - lastUpdateMs > maxAgeMs;
}

Actuator::Actuator(Sensor *sensor, String ActuatorName)
{
    this->sensor = sensor;
    isInitialized = false;
    id[0] = '\0';
    actuatorName = ActuatorName;
}
Actuator::Actuator()
{
    isInitialized = false;
    id[0] = '\0';
}
void Actuator::SetActuatorValue(String stringValue, String unit)
{
    if (handleStringFunc != nullptr)
        handleStringFunc(stringValue, unit);
    changed = true;
    if (sensor != nullptr)
        sensor->SetStringValue(stringValue);
}
void Actuator::SetActuatorValue(float numericValue, String unit)
{
    if (handleNumericFunc != nullptr)
        handleNumericFunc(numericValue, unit);
    changed = true;
    if (sensor != nullptr)
        sensor->SetNumericValue(numericValue);
}

void Actuator::RegisterFunctionForStringValue(
    void (*handleFunc)(String commandValue, String Unit))
{
    handleStringFunc = handleFunc;
}

void Actuator::RegisterFunctionForNumericValue(
    void (*handleFunc)(float value, String Unit))
{
    handleNumericFunc = handleFunc;
}

String Actuator::GetName()
{
    return actuatorName;
}

Sensor *Actuator::GetSensor()
{
    return sensor;
}

bool Actuator::HasChanged()
{
    return changed;
}

void Actuator::MarkAsRead()
{
    changed = false;
}

bool Actuator::IsSensorOfThis(const char *sensorId)
{
    return sensor != nullptr && !strcmp(sensorId, sensor->id);
}

String Actuator::SerializeResponse(const Time &dateTime)
{
    JsonDocument doc;
    doc[DTtype] = ActionResponseType;
    doc[DTSourceId] = id;
    doc[DTtimeCreated] = dateTime.ToJSONString();
    doc[DTvalueName] = sensor->GetValueName();
    doc[DTstringValue] = sensor->GetStringValue();
    doc[DTnumericValue] = sensor->GetNumericValue();
    doc[DTvalueUnit] = sensor->GetValueUnit();
    doc[DTResponseSourceId] = lastActionId;
    String json;
    serializeJson(doc, json);
    return json;
};

String Actuator::SerializeActuator(const char *deviceId)
{
    JsonDocument doc;
    doc[DTid] = isInitialized ? id : EmptyId;
    doc[DTtype] = ActuatorType;
    doc[DTvalueName] = actuatorName;
    doc[DTSourceDeviceId] = deviceId;
    doc[DTSensorId] = sensor->id;
    String json;
    serializeJson(doc, json);
    return json;
}
