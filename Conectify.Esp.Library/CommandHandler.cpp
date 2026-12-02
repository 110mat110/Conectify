#include <Arduino.h>
#include <ArduinoJson.h>
#include "CommandHandler.h"
#include "ConstantsDeclarations.h"
#include "EEPRomHandler.h"
#include "GlobalVariables.h"
#include "DebugMessageLib.h"
#include "DecodingFunctions.h"
#include "MainFunctions.h"

void SendCommandResponseToServer(const String &commandId, const char *response);

void HandleCommand(const String &commandId, const String &commandText, float commandValue, const String &commandTextParameter, uint64_t timeCreated)
{
  DebugMessage("Received command " + commandText + " with param " + commandTextParameter + " and " + String(commandValue));
  GlobalVariables *globals = GetGlobalVariables();
  BaseDevice &device = globals->baseDevice;

  if (commandText == CommandWifiName)
  {
    commandTextParameter.toCharArray(device.ssid, WiFiLength);
  }
  else if (commandText == CommandWifiPassword)
  {
    // the web page shows EmptyPassword instead of the stored password, sending it back keeps the stored one
    if (commandTextParameter != EmptyPassword)
      commandTextParameter.toCharArray(device.password, WiFiLength);
  }
  else if (commandText == CommandSetId)
  {
    commandTextParameter.toCharArray(device.id, IdStringLength);
  }
  else if (commandText == CommandSetName)
  {
    commandTextParameter.toCharArray(device.Name, UserInputStringLength);
  }
  else if (commandText == CommandSetAddress)
  {
    commandTextParameter.toCharArray(device.serverUrl, ServerAddressLength);
  }
  else if (commandText == CommandSetPort)
  {
    commandTextParameter.toCharArray(device.port, PortLength);
  }
  else if (commandText == CommandWifiRefreshTimer)
  {
    globals->SetWiFiTimerInSeconds(commandValue);
  }
  else if (commandText == CommandSensorTimer)
  {
    globals->SetSensoricTimerInSeconds(commandValue);
  }
  else if (commandText == CommandDebugMessage)
  {
    device.debugMessage = commandValue == 1;
  }
  else if (commandText == CommandClearEEPRom)
  {
    DebugMessage("Clearing eeprom");
    ClearStorage();
    globals->RestartReq = true;
  }
  else if (commandText == CommandTriggerSensor)
  {
    globals->SensoricTimer.SetForceTrigger();
  }
  else if (commandText == CommandReconnectWifi)
  {
    RequestWifiReconnect();
  }
  else if (commandText == CommandSaveToEEPRom)
  {
    globals->EEPROMWriteReq = true;
  }
  else if (commandText == CommandReboot)
  {
    globals->RestartReq = true;
  }
  else if (commandText == CommandSaveDevice)
  {
    SaveBaseDevice(device);
    RegisterBaseDevice(device);
  }
  else if (commandText == CommandActivityCheck)
  {
    // the server sends the activity check every hour, it keeps the device clock in sync
    if (timeCreated > 0)
    {
      int64_t driftMs = (int64_t)(timeCreated - globals->dateTime.Now());
      globals->dateTime.decodeTime(timeCreated);
      DebugMessage("Time synchronised, difference " + String((long)driftMs) + " ms");
    }
    SendCommandResponseToServer(commandId, IsDeviceHealthy() ? CommandResponseActive : CommandResponseBroken);
  }
  else if (commandText == CommandUpdateAvailable)
  {
    RequestUpdateCheck();
  }
  else
  {
    DebugMessage("Unknown command " + commandText);
  }
}

void SendCommandResponseToServer(const String &commandId, const char *response)
{
  if (commandId.isEmpty())
  {
    DebugMessage("Do not have original command ID. Not sending response to websocket");
    return;
  }

  JsonDocument doc;
  doc[DTtype] = CommandResponseType;
  doc[DTSourceId] = commandId;
  doc[DTtimeCreated] = GetGlobalVariables()->dateTime.ToJSONString();
  doc[DTvalueName] = response;
  doc[DTstringValue] = "";
  doc[DTnumericValue] = 0;
  doc[DTvalueUnit] = "";
  String json;
  serializeJson(doc, json);

  SendViaWebSocket(json);
}
