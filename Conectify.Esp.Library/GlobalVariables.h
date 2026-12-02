#ifndef GlobalVariables_h
#define GlobalVariables_h

#include <Arduino.h>
#include "Sensors.h"
#include "BaseDevice.h"
#include "TickTimer.h"

class GlobalVariables{
public:
    Sensor *sensorsArr = nullptr;
    Actuator *actuatorsArr = nullptr;
    byte sensorsArrSize = 0;
    byte actuatorArrSize = 0;

    Time dateTime = Time();
    BaseDevice baseDevice{};

    TickTimer TimeHandler = TickTimer(1);
    TickTimer WifiTimer = TickTimer(120);
    TickTimer SensoricTimer = TickTimer(1);
    TickTimer WebSocketPingTimer = TickTimer(30);

    bool initialized = false;

    bool RestartReq = false;
    bool EEPROMWriteReq = false;

    GlobalVariables(){};

    void SetLedON();
    void SetLedOFF();
    void InvertLed();
    // Status LED of the library (WiFi connecting / access point / USB command). pin < 0 turns it off.
    // Default is GPIO2, active LOW. Call it before StartupMandatoryRoutine.
    void SetStatusLed(int pin, bool activeLow = true);
    void SetWiFiTimerInSeconds(int secondsPerTimer);
    void SetSensoricTimerInSeconds(int secondsPerTimer);
    bool RestartRequired();
    bool EEPROMWriteRequired();

    private:
    int statusLedPin = 2;
    bool statusLedActiveLow = true;
    bool ledOn = false;
    void SetLed();
};

GlobalVariables* GetGlobalVariables();

#endif
