#if defined(ARDUINO_ARCH_ESP8266)
#include <ESP8266WiFi.h>
#elif defined(ESP32)
#include <WiFi.h>
#include <esp_wifi.h>
#else
#error Architecture unrecognized by this code.
#endif

#include <ArduinoWebsockets.h>
#include "MainFunctions.h"
#include <Arduino.h>
#include "EEPRomHandler.h"
#include "TickTimer.h"
#include "Sensors.h"
#include "BaseDevice.h"
#include "DecodingFunctions.h"
#include "DebugMessageLib.h"
#include "GlobalVariables.h"
#include "USBComm.h"
#include "CommandHandler.h"
#include "WebUi.h"
#include "Updater.h"
#include "WebsocketTcpClient.h"
#include <memory>

using namespace websockets;

const unsigned long WifiConnectTimeoutMs = 15000;   // one attempt to connect to WiFi
const unsigned long StatusLedBlinkMs = 500;         // status LED blinks while connecting to WiFi
const unsigned long WiFiStatusCacheMs = 100;        // IsWiFi() is called several times per loop
const unsigned long WebSocketPongTimeoutMs = 90000; // if no ping response for this long, connection is considered dead even if socket looks open
const unsigned long WebsocketRetryMinMs = 1000;     // server unreachable while WiFi works: the first retry after 1 s,
const unsigned long WebsocketRetryMaxMs = 10000;    // then twice as long each time, at most 10 s
const unsigned long RestartDelayMs = 200;           // lets a web page or websocket answer leave before a restart
const unsigned long MinActivityAgeMs = 600000;      // a sensor without a value for 3 sensor periods (at least 10 min) is broken

enum class WifiState : uint8_t
{
  Offline,    // waiting for the next attempt (WiFi timer), access point runs after a failed attempt
  Connecting, // WiFi.begin was called, waiting for the result
  Connected
};

const IPAddress accessPointIP(192, 168, 4, 1);
const IPAddress accessPointMask(255, 255, 255, 0);

USBComm usb;
WebsocketsClient websocketClient;
Value *watchedValuesArray = nullptr;
int valuesArrayLength = 0;
String softwareId = "";
Updater updater;

WifiState wifiState = WifiState::Offline;
unsigned long wifiAttemptStartMs = 0;
unsigned long statusLedToggleMs = 0;
bool wifiReconnectRequested = false;
bool updateCheckRequested = false;

unsigned long lastWebSocketPongMillis = 0;
unsigned long nextWebsocketAttemptMs = 0;
unsigned long websocketRetryDelayMs = 0;

void InitializeDevice(int psensorArrSize, int pactuatorArrSize, void (*SensorsDeclarations)());
void InitializeNetwork();
void ServiceWifi();
void ServiceWebsocket();
void ReceiveSerialConnection();
void ReceivedMessageRoutine();
void SendAllSensorsToServerIfNeeded();
void CreateBaseDevice();
void RegisterAllEntities();
void AskServerForTime();
void onMessageCallback(WebsocketsMessage message);
void onEventsCallback(WebsocketsEvent event, String data);

void StartupMandatoryRoutine(int psensorArrSize, int pactuatorArrSize, void (*SensorsDeclarations)())
{
  Serial.begin(115200);
  InitializeDevice(psensorArrSize, pactuatorArrSize, SensorsDeclarations);
  DebugMessage("Mandatory setup here! Sensors: " + String(psensorArrSize) + " Actuators: " + String(pactuatorArrSize));
  InitializeNetwork();
  DebugMessage("-------- END SETUP -------");
}

void LoopMandatoryRoutines()
{
  GlobalVariables *globals = GetGlobalVariables();
  ReceiveSerialConnection();
  ReceivedMessageRoutine();
  if (globals->RestartRequired())
  {
    DebugMessage("Restarting");
    delay(RestartDelayMs);
    ESP.restart();
  }

  if (globals->EEPROMWriteRequired())
  {
    SaveBaseDevice(globals->baseDevice);
    RegisterAllEntities();
  }

  HandleWebServer();
  ServiceWifi();

  if (wifiState == WifiState::Connected)
  {
    if (IsUpdateIdSet())
    {
      updater.TryUpdate(softwareId.c_str(), updateCheckRequested);
    }
    else if (updateCheckRequested)
    {
      DebugMessage("Update requested, but the software ID is not set");
    }
    updateCheckRequested = false;
  }

  ServiceWebsocket();
}

#pragma region Device
void DeclareSensorArraysInternal(int psensorArrSize, int pactuatorArrSize)
{
  GlobalVariables *globals = GetGlobalVariables();
  globals->sensorsArrSize = psensorArrSize;
  globals->actuatorArrSize = pactuatorArrSize;
  globals->sensorsArr = new Sensor[globals->sensorsArrSize];
  globals->actuatorsArr = new Actuator[globals->actuatorArrSize];
}

void InitializeDevice(int psensorArrSize, int pactuatorArrSize, void (*SensorsDeclarations)())
{
  GlobalVariables *globals = GetGlobalVariables();
  CreateBaseDevice();
  DeclareSensorArraysInternal(psensorArrSize, pactuatorArrSize);

  (*SensorsDeclarations)();

  LoadSensors(globals->sensorsArr, globals->sensorsArrSize);
  LoadActuators(globals->actuatorsArr, globals->actuatorArrSize);
}

void CreateBaseDevice()
{
  GlobalVariables *globals = GetGlobalVariables();
  ReadBaseDevice(globals->baseDevice);
  globals->SetWiFiTimerInSeconds(globals->baseDevice.WiFiTimer > 0 ? globals->baseDevice.WiFiTimer : 120);
  globals->SetSensoricTimerInSeconds(globals->baseDevice.SensorTimer > 0 ? globals->baseDevice.SensorTimer : 60);
}

// Sensors of actuators get values only from commands, the activity check does not watch them
bool IsActuatorSensor(const Sensor &sensor)
{
  GlobalVariables *globals = GetGlobalVariables();
  for (int i = 0; i < globals->actuatorArrSize; i++)
  {
    if (globals->actuatorsArr[i].GetSensor() == &sensor)
      return true;
  }
  return false;
}

bool IsDeviceHealthy()
{
  GlobalVariables *globals = GetGlobalVariables();
  unsigned long maxAgeMs = max(3UL * globals->SensoricTimer.intervalMS, MinActivityAgeMs);
  for (int i = 0; i < globals->sensorsArrSize; i++)
  {
    Sensor &sensor = globals->sensorsArr[i];
    if (!sensor.checkActivity || IsActuatorSensor(sensor))
      continue;
    if (sensor.IsStale(maxAgeMs))
    {
      DebugMessage("Sensor " + sensor.GetName() + " " + sensor.GetValueName() + " has no new value, reporting broken");
      return false;
    }
  }
  return true;
}
#pragma endregion

#pragma region WiFi
// WiFi.status() == WL_CONNECTED is not reliable on ESP32-C3, the connection is checked directly:
// associated with the configured network and an IP address assigned
bool CheckWiFi()
{
  const char *ssid = GetGlobalVariables()->baseDevice.ssid;
  if (ssid[0] == '\0' || (uint32_t)WiFi.localIP() == 0)
    return false;
#if defined(ESP32)
  wifi_ap_record_t accessPoint;
  if (esp_wifi_sta_get_ap_info(&accessPoint) != ESP_OK)
    return false;
  return strncmp((const char *)accessPoint.ssid, ssid, sizeof(accessPoint.ssid)) == 0;
#else
  return WiFi.status() == WL_CONNECTED && WiFi.SSID() == ssid;
#endif
}

bool IsWiFi()
{
  static unsigned long lastCheckMs = 0;
  static bool checked = false;
  static bool connected = false;
  unsigned long now = millis();
  if (!checked || now - lastCheckMs >= WiFiStatusCacheMs)
  {
    connected = CheckWiFi();
    lastCheckMs = now;
    checked = true;
  }
  return connected;
}

bool IsAccessPointRunning()
{
  return (WiFi.getMode() & WIFI_AP) != 0;
}

void StartAccessPoint()
{
  if (IsAccessPointRunning())
    return;
  WiFi.softAPConfig(accessPointIP, accessPointIP, accessPointMask);
  WiFi.softAP("ConectifyAP", emptyString, 2, 0, 1);
  DebugMessage("AP created " + WiFi.softAPIP().toString());
  GetGlobalVariables()->SetLedON();
}

void StopAccessPoint()
{
  if (!IsAccessPointRunning())
    return;
  WiFi.softAPdisconnect(true); // also leaves the AP mode, the device runs as a WiFi station only
  DebugMessage("AP stopped");
}

void OnWifiAttemptFailed()
{
  GlobalVariables *globals = GetGlobalVariables();
  DebugMessage("Could not connect to wifi, next attempt in " + String(globals->WifiTimer.intervalMS / 1000) + " s");
  wifiState = WifiState::Offline;
  globals->WifiTimer.ResetTimer();
  StartAccessPoint();
}

void OnWifiConnected()
{
  wifiState = WifiState::Connected;
  DebugMessage("Successfully connected! Local ip: " + WiFi.localIP().toString());
  GetGlobalVariables()->SetLedOFF();
  StopAccessPoint();
  RegisterAllEntities();
  AskServerForTime();
  nextWebsocketAttemptMs = millis();
  websocketRetryDelayMs = 0;
}

// Starts one attempt, the result is picked up by ServiceWifi
void StartWifiConnection()
{
  GlobalVariables *globals = GetGlobalVariables();
  BaseDevice &device = globals->baseDevice;
  wifiReconnectRequested = false;
  globals->WifiTimer.ResetTimer();

  if (device.ssid[0] == '\0')
  {
    DebugMessage("WiFi is not configured");
    OnWifiAttemptFailed();
    return;
  }

  // SECURITY: prints the WiFi password while DEBUG_PRINT_SECRETS is on
  DebugMessage("Connecting to WiFi " + String(device.ssid) + " with pass: " + String(DebugSecret(device.password)));
  WiFi.disconnect();
  WiFi.begin(device.ssid, device.password);
  wifiState = WifiState::Connecting;
  wifiAttemptStartMs = millis();
}

void InitializeNetwork()
{
  const char *name = GetGlobalVariables()->baseDevice.Name;
  WiFi.persistent(false); // the credentials are in the device configuration, the WiFi driver does not need its own copy in flash
#if defined(ESP32)
  if (name[0] != '\0')
    WiFi.setHostname(name); // ESP32 takes the hostname only before the station starts
  WiFi.mode(WIFI_STA);
#else
  WiFi.mode(WIFI_STA);
  if (name[0] != '\0')
    WiFi.hostname(name);
#endif

  StartWebServer();
  StartWifiConnection();

  // At startup wait for the result, so the sketch setup runs with the network ready (or with the access point).
  // It returns as soon as the WiFi connects, at the latest after WifiConnectTimeoutMs.
  while (wifiState == WifiState::Connecting)
  {
    ServiceWifi();
    delay(10);
  }
}

void ServiceWifi()
{
  GlobalVariables *globals = GetGlobalVariables();
  bool connected = IsWiFi();

  switch (wifiState)
  {
  case WifiState::Connecting:
    if (connected)
    {
      OnWifiConnected();
    }
    else if (millis() - wifiAttemptStartMs >= WifiConnectTimeoutMs)
    {
      OnWifiAttemptFailed();
    }
    else if (millis() - statusLedToggleMs >= StatusLedBlinkMs)
    {
      statusLedToggleMs = millis();
      globals->InvertLed();
    }
    break;

  case WifiState::Connected:
    if (!connected)
    {
      DebugMessage("WiFi connection lost, next attempt in " + String(globals->WifiTimer.intervalMS / 1000) + " s");
      wifiState = WifiState::Offline;
      globals->WifiTimer.ResetTimer();
      websocketClient.close();
    }
    else
    {
      // already connected to the configured network
      wifiReconnectRequested = false;
    }
    break;

  case WifiState::Offline:
    if (connected)
    {
      // the WiFi driver reconnected by itself
      OnWifiConnected();
    }
    else if (wifiReconnectRequested || globals->WifiTimer.IsTriggered())
    {
      StartWifiConnection();
    }
    break;
  }
}

void RequestWifiReconnect()
{
  wifiReconnectRequested = true;
}
#pragma endregion

#pragma region Server
bool ConnectWebsocket()
{
  BaseDevice &device = GetGlobalVariables()->baseDevice;
  String path = inputWebSocketSuffix + String(device.id) + "/";
  DebugMessage("Starting web socket " + String(device.serverUrl) + ":" + String(device.port) + path);

  websocketClient = WebsocketsClient(std::make_shared<WebsocketTcpClient>());
  websocketClient.onMessage(onMessageCallback);
  websocketClient.onEvent(onEventsCallback);
  bool connected = websocketClient.connect(device.serverUrl, String(device.port).toInt(), path);
  lastWebSocketPongMillis = millis();
  GetGlobalVariables()->WebSocketPingTimer.ResetTimer();
  if (connected)
  {
    websocketClient.ping();
  }
  return connected;
}

// While WiFi works the websocket reconnects continuously. When the server does not answer, the attempts
// slow down from 1 s to 10 s, so the loop is not blocked by back to back attempts.
void ServiceWebsocket()
{
  if (websocketClient.available())
  {
    SendAllSensorsToServerIfNeeded();
    websocketClient.poll();

    if (GetGlobalVariables()->WebSocketPingTimer.IsTriggered())
    {
      websocketClient.ping();
    }

    if (millis() - lastWebSocketPongMillis > WebSocketPongTimeoutMs)
    {
      DebugMessage("Websocket looks open but server stopped responding to pings. Forcing reconnect");
      websocketClient.close();
      nextWebsocketAttemptMs = millis();
    }
    return;
  }

  if (wifiState != WifiState::Connected || (long)(millis() - nextWebsocketAttemptMs) < 0)
  {
    return;
  }

  if (ConnectWebsocket())
  {
    websocketRetryDelayMs = 0;
    return;
  }

  websocketRetryDelayMs = websocketRetryDelayMs == 0 ? WebsocketRetryMinMs : min(websocketRetryDelayMs * 2, WebsocketRetryMaxMs);
  nextWebsocketAttemptMs = millis() + websocketRetryDelayMs;
  DebugMessage("Websocket connection failed, next attempt in " + String(websocketRetryDelayMs / 1000) + " s");
}

bool SendViaWebSocket(String message)
{
  if (!websocketClient.available())
  {
    // the main loop connects again
    DebugMessage("Cannot send message, websocket is not active");
    return false;
  }

  DebugMessage("Sending via websocket: " + message);
  websocketClient.send(message);
  // send() reports success either way, a frame that could not be written closes the connection
  return websocketClient.available();
}

void SendAllSensorsToServerIfNeeded()
{
  GlobalVariables *globals = GetGlobalVariables();
  for (int i = 0; i < globals->actuatorArrSize; i++)
  {
    if (globals->actuatorsArr[i].HasChanged())
    {
      DebugMessage("--------- Actuator response ------------------------");
      if (!SendViaWebSocket(globals->actuatorsArr[i].SerializeResponse(globals->dateTime)))
      {
        // stays changed, so it goes out once the connection is back
        return;
      }
      globals->actuatorsArr[i].MarkAsRead();
    }
  }
  for (int i = 0; i < globals->sensorsArrSize; i++)
  {
    if (globals->sensorsArr[i].HasChanged())
    {
      if (globals->sensorsArr[i].isInitialized)
      {
        DebugMessage("--------- Sensor Value ------------------------");
        if (!SendViaWebSocket(globals->sensorsArr[i].SerializeValue(globals->dateTime)))
        {
          return;
        }
      }
      globals->sensorsArr[i].MarkAsRead();
    }
  }
}

void RegisterAllEntities()
{
  DebugMessage("Registering entities");
  if (!IsWiFi())
  {
    DebugMessage("Not online. Cannot register any device!");
    return;
  }

  GlobalVariables *globals = GetGlobalVariables();
  RegisterBaseDevice(globals->baseDevice);
  SaveBaseDevice(globals->baseDevice);
  for (int i = 0; i < globals->sensorsArrSize; i++)
  {
    RegisterSensor(globals->sensorsArr[i], globals->baseDevice);
    DebugMessage("Sensor registered with ID: " + String(globals->sensorsArr[i].id));
  }
  SaveSensorIDs(globals->sensorsArr, globals->sensorsArrSize);
  for (int i = 0; i < globals->actuatorArrSize; i++)
  {
    RegisterActuator(globals->actuatorsArr[i], globals->baseDevice);
    DebugMessage("Actuator registered with ID: " + String(globals->actuatorsArr[i].id));
  }
  SaveActuatorIDs(globals->actuatorsArr, globals->actuatorArrSize);
}

void AskServerForTime()
{
  DebugMessage("Requesting time");
  uint64_t serverTimeMs = 0;
  if (RequestTime(GetGlobalVariables()->baseDevice, serverTimeMs))
  {
    GetGlobalVariables()->dateTime.decodeTime(serverTimeMs);
    DebugMessage("Time set to " + Uint64ToString(serverTimeMs));
  }
  else
  {
    DebugMessage("Server did not send the time, it gets synchronised by the next activity check");
  }
}

void onEventsCallback(WebsocketsEvent event, String data)
{
  if (event == WebsocketsEvent::GotPong)
  {
    lastWebSocketPongMillis = millis();
  }
  else if (event == WebsocketsEvent::ConnectionOpened)
  {
    DebugMessage("Websocket connection opened");
    lastWebSocketPongMillis = millis();
  }
  else if (event == WebsocketsEvent::ConnectionClosed)
  {
    DebugMessage("Websocket connection closed");
  }
}

void HandleIncomingValue(String source, float value, String stringValue, String unit)
{
  if (valuesArrayLength == 0)
  {
    DebugMessage("Values array is empty");
    return;
  }

  for (int i = 0; i < valuesArrayLength; i++)
  {
    if (source == watchedValuesArray[i].SourceId)
    {
      watchedValuesArray[i].hasChanged = true;
      watchedValuesArray[i].NumericValue = value;
      watchedValuesArray[i].stringValue = stringValue;
      watchedValuesArray[i].unit = unit;
      DebugMessage("Set values for " + source);
      return;
    }
  }
}

void onMessageCallback(WebsocketsMessage message)
{
  DebugMessage("Got websocket: " + message.data());
  GlobalVariables *globals = GetGlobalVariables();
  decodeIncomingJson(
      message.data(),
      HandleCommand,
      HandleIncomingValue,
      globals->actuatorsArr,
      globals->actuatorArrSize);
}
#pragma endregion

#pragma region Serial
void ReceiveSerialConnection()
{
  while (Serial.available() > 0)
  {
    usb.ProcessIncomingChar((char)Serial.read());
  }
}

void ReceivedMessageRoutine()
{
  if (usb.ReadMessage())
  {
    DebugMessage("Received message routine");
  }
}
#pragma endregion

#pragma region Update
void SetWatchDog(Value valuesArray[], int valuesLength)
{
  valuesArrayLength = valuesLength;
  watchedValuesArray = valuesArray;
}

void SetSoftwareId(String id)
{
  softwareId = id;
}

bool IsUpdateIdSet()
{
  if (softwareId.length() != 32)
    return false;
  for (int i = 0; i < 32; i++)
  {
    if (!isxdigit(softwareId[i]))
      return false;
  }
  return true;
}

void RequestUpdateCheck()
{
  updateCheckRequested = true;
}
#pragma endregion
