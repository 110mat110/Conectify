#include "GlobalVariables.h"
#include "DebugMessageLib.h"
#include <Arduino.h>

GlobalVariables *globals = nullptr;

GlobalVariables *GetGlobalVariables()
{
  if (globals == nullptr)
  {
    globals = new GlobalVariables();
    globals->TimeHandler.intervalMS = 100;
    globals->SensoricTimer.SetForceTrigger();
  }
  return globals;
}

void GlobalVariables::SetWiFiTimerInSeconds(int secondsPerTimer)
{
  WifiTimer.intervalMS = secondsPerTimer * 1000;
  baseDevice.WiFiTimer = secondsPerTimer;
}
void GlobalVariables::SetSensoricTimerInSeconds(int secondsPerTimer)
{
  SensoricTimer.intervalMS = secondsPerTimer * 1000;
  baseDevice.SensorTimer = secondsPerTimer;
}

void GlobalVariables::SetStatusLed(int pin, bool activeLow)
{
  statusLedPin = pin;
  statusLedActiveLow = activeLow;
}

void GlobalVariables::InvertLed()
{
  ledOn = !ledOn;
  SetLed();
}

void GlobalVariables::SetLedON()
{
  ledOn = true;
  SetLed();
}

void GlobalVariables::SetLedOFF()
{
  ledOn = false;
  SetLed();
}

void GlobalVariables::SetLed()
{
  if (statusLedPin < 0)
    return;
  pinMode(statusLedPin, OUTPUT);
  digitalWrite(statusLedPin, ledOn != statusLedActiveLow ? HIGH : LOW);
}

bool GlobalVariables::RestartRequired()
{
  if (RestartReq)
  {
    RestartReq = false;
    return true;
  }
  return false;
}

bool GlobalVariables::EEPROMWriteRequired()
{
  if (EEPROMWriteReq)
  {
    EEPROMWriteReq = false;
    return true;
  }
  return false;
}
