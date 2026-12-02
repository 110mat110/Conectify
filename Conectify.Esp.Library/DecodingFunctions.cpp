#if defined(ARDUINO_ARCH_ESP8266)
#include <ESP8266WiFi.h>
#include <ESP8266HTTPClient.h>
#elif defined(ESP32)
#include <WiFi.h>
#include <HTTPClient.h>
#else
#error Architecture unrecognized by this code.
#endif

#include <Arduino.h>
#include "DecodingFunctions.h"
#include <ArduinoJson.h>
#include "BaseDevice.h"
#include "Sensors.h"
#include "DebugMessageLib.h"
#include "ConstantsDeclarations.h"

struct HTTPResponse
{
  bool success = false;
  String payload;
  int code = -1;
};

// GET when payload is null, POST otherwise. Up to 3 attempts, a 400 or 404 answer is not repeated.
HTTPResponse HTTPRequest(const String &url, const String *payload)
{
  HTTPResponse response;
  DebugMessage("Sending request to: " + url);
  if (payload != nullptr)
  {
    DebugMessage("Payload: " + *payload);
  }

  for (int attempt = 0; attempt < 3; attempt++)
  {
    WiFiClient client;
    HTTPClient http;
    http.begin(client, url);
    int httpCode;
    if (payload != nullptr)
    {
      http.addHeader(HeaderContentType, HeaderJsonContentType);
      httpCode = http.POST(*payload);
    }
    else
    {
      httpCode = http.GET();
    }
    DebugMessage("Got response: " + String(httpCode));
    response.success = httpCode == HttpOKCode;
    response.code = httpCode;
    if (response.success)
    {
      response.payload = http.getString();
      DebugMessage("With payload: " + response.payload);
    }
    http.end();

    if (response.success || httpCode == 400 || httpCode == 404)
    {
      break;
    }
  }

  return response;
}

HTTPResponse HTTPGet(const String &url)
{
  return HTTPRequest(url, nullptr);
}

HTTPResponse HTTPPost(const String &url, const String &payload)
{
  return HTTPRequest(url, &payload);
}

String GetServerUrl(const BaseDevice &baseDevice, const char *path)
{
  return httpPrefix + String(baseDevice.serverUrl) + ":" + String(baseDevice.port) + path;
}

// The server answers with the ID as a JSON string
void DecodeId(String payload, char *id)
{
  payload.trim();
  if (payload.startsWith("\""))
  {
    payload.remove(0, 1);
  }
  if (payload.endsWith("\""))
  {
    payload.remove(payload.length() - 1);
  }
  payload.toCharArray(id, IdStringLength);
}

#pragma region Device
String SerializeDevice(BaseDevice &baseDevice, bool useId)
{
  JsonDocument doc;
  doc[DTid] = useId ? baseDevice.id : EmptyId;
  doc[DTtype] = IoTDeviceType;
  doc[DTipAddress] = WiFi.localIP().toString();
  doc[DTmacAddress] = WiFi.macAddress();
  doc[DTdeviceName] = baseDevice.Name;
  String json;
  serializeJson(doc, json);
  return json;
}

void RegisterBaseDevice(BaseDevice &baseDevice)
{
  String url = GetServerUrl(baseDevice, inputDeviceSuffix);

  HTTPResponse response = HTTPPost(url, SerializeDevice(baseDevice, true));

  if (response.code == 400)
  {
    response = HTTPPost(url, SerializeDevice(baseDevice, false));
  }
  if (response.success)
  {
    DecodeId(response.payload, baseDevice.id);
    DebugMessage("Base device id set to: " + String(baseDevice.id));
  }
  else
  {
    DebugMessage("Was not able to initialize device!");
  }
}

#pragma endregion

#pragma region Sensor
// The last value known by the server, so actuators do not have to remember their state
void LoadLastValue(Sensor &sensor, BaseDevice &baseDevice)
{
  DebugMessage("Loading sensor last value");
  HTTPResponse response = HTTPGet(GetServerUrl(baseDevice, lastSensorValue) + sensor.id);
  if (!response.success)
  {
    return;
  }

  JsonDocument root;
  auto error = deserializeJson(root, response.payload);
  if (error)
  {
    DebugMessage("deserializeJson() failed: " + String(error.c_str()) + " " + response.payload);
    return;
  }

  sensor.SetStringValue(root[DTstringValue] | "");
  sensor.SetNumericValue(root[DTnumericValue] | 0.0f);
}

void RegisterSensor(Sensor &sensor, BaseDevice &baseDevice)
{
  DebugMessage("-------------Registering sensor-------------------");
  String url = GetServerUrl(baseDevice, inputSensorSuffix);

  HTTPResponse response = HTTPPost(url, sensor.SerializeSensor(baseDevice.id));
  // repeat with no ID to ensure that invalid ID is not an issue
  if (response.code == 400)
  {
    DebugMessage("Got invalid parameter. Most probably ID, trying with empty id instead!");
    sensor.isInitialized = false;
    response = HTTPPost(url, sensor.SerializeSensor(baseDevice.id));
  }

  if (response.success)
  {
    DecodeId(response.payload, sensor.id);
    sensor.isInitialized = true;
    DebugMessage("Sensor has saved ID: " + String(sensor.id));

    LoadLastValue(sensor, baseDevice);
  }
  DebugMessage("---------------END Reg. SENSOR-------------------");
}
#pragma endregion

#pragma region IncomingValue
uint64_t ReadTimeCreated(JsonVariantConst value)
{
  if (value.is<const char *>())
  {
    return strtoull(value.as<const char *>(), NULL, 10);
  }
  // as double: works with and without 64 bit integer support in ArduinoJson, unix milliseconds fit in 53 bits
  double time = value | 0.0;
  return time > 0 ? (uint64_t)time : 0;
}

void decodeIncomingJson(const String &incomingJson,
                        CommandHandlerFunc handleCommand,
                        ValueHandlerFunc handleValues,
                        Actuator *actuators,
                        byte actuatorsLength)
{
  JsonDocument root;
  auto error = deserializeJson(root, incomingJson);

  if (error)
  {
    DebugMessage("deserializeJson() failed: " + String(error.c_str()) + " " + incomingJson);
    return;
  }

  String messageType = root[DTtype] | "";

  if (messageType == CommandType)
  {
    handleCommand(root[DTid] | "", root[DTvalueName] | "", root[DTnumericValue] | 0.0f, root[DTstringValue] | "",
                  ReadTimeCreated(root[DTtimeCreatedIncoming]));
    return;
  }

  if (messageType == ActionType)
  {
    DebugMessage("recognized action");

    String destinationId = root[DTdestinationId] | "";
    if (destinationId.isEmpty())
    {
      DebugMessage("got empty destination");
      return;
    }

    DebugMessage("Message for: " + destinationId);
    for (int i = 0; i < actuatorsLength; i++)
    {
      if (actuators[i].isInitialized && destinationId == actuators[i].id)
      {
        DebugMessage("Found target!");
        actuators[i].lastActionId = root[DTid] | "";
        String unit = root[DTvalueUnit] | "";
        if (!root[DTstringValue].isNull())
          actuators[i].SetActuatorValue(root[DTstringValue].as<String>(), unit);
        if (!root[DTnumericValue].isNull())
          actuators[i].SetActuatorValue(root[DTnumericValue].as<float>(), unit);
      }
    }
    return;
  }

  if (messageType == ValueType)
  {
    handleValues(root[DTSourceId] | "", root[DTnumericValue] | 0.0f, root[DTstringValue] | "", root[DTvalueUnit] | "");
    return;
  }

  DebugMessage("Unknown message type " + messageType);
}

bool RequestTime(const BaseDevice &baseDevice, uint64_t &serverTimeMs)
{
  HTTPResponse response = HTTPGet(GetServerUrl(baseDevice, timeSuffix));
  if (!response.success)
  {
    return false;
  }
  serverTimeMs = strtoull(response.payload.c_str(), NULL, 10);
  return serverTimeMs > 0;
}
#pragma endregion

#pragma region Actuator
void RegisterActuator(Actuator &actuator, BaseDevice &baseDevice)
{
  DebugMessage("-------------Registering actuator-------------------");

  String url = GetServerUrl(baseDevice, inputActuatorSuffix);

  HTTPResponse response = HTTPPost(url, actuator.SerializeActuator(baseDevice.id));
  // repeat with no ID to ensure that invalid ID is not an issue
  if (response.code == 400)
  {
    DebugMessage("Got invalid parameter. Most probably ID, trying with empty id instead!");
    actuator.isInitialized = false;
    response = HTTPPost(url, actuator.SerializeActuator(baseDevice.id));
  }

  if (response.success)
  {
    DecodeId(response.payload, actuator.id);
    actuator.isInitialized = true;
    DebugMessage("Actuator has saved ID: " + String(actuator.id));
  }
  DebugMessage("-------------End reg. actuator--------------------");
}
#pragma endregion
