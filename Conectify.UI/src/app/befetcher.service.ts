import { Injectable } from '@angular/core';
import { HttpClient, HttpHeaders } from '@angular/common/http';
import { Observable } from 'rxjs';
import { Sensor } from 'src/models/sensor';
import { AdressesService } from './adresses.service';
import { MessagesService } from './messages.service';
import { BaseInputType } from 'src/models/extendedValue';
import { Actuator } from 'src/models/actuator';
import { WebsocketAction } from 'src/models/InputBareValue';
import { OutputCreatorService } from './output-creator.service';
import { Device } from 'src/models/thing';
import { ApiMetadata, ApiMetadataConnector, Metadata, MetadataTargetKind } from 'src/models/metadata';
import { AddDashboardApi, EditDashboardApi } from 'src/models/Dashboard/addDashboardApi';
import { DashboardApi } from 'src/models/Dashboard/DashboardApi';
import { AddDashboardDeviceApi } from 'src/models/Dashboard/DashboardDevice';
import { EditDashboardDeviceApi } from 'src/models/Dashboard/EditDashboardDeviceApi';
import { UiSensor } from 'src/models/UiSensor';
import { UiActuator } from 'src/models/UiActuator';

@Injectable({
  providedIn: 'root'
})
export class BEFetcherService {
  httpOptions = {
    headers: new HttpHeaders({ 'Content-Type': 'application/json' })
  };

  isRegistered: boolean = false;

  constructor(private http: HttpClient, private adresses: AdressesService, private messenger: MessagesService, private ocs: OutputCreatorService) { }

  getUiSensors(): Observable<UiSensor[]> {
    return this.http.get<UiSensor[]>(this.adresses.getUiSensors());
  }

  getUiActuators(): Observable<UiActuator[]> {
    return this.http.get<UiActuator[]>(this.adresses.getUiActuators());
  }

  getUiSensorValues(id: string): Observable<BaseInputType[]> {
    return this.http.get<BaseInputType[]>(this.adresses.getUiSensorValues(id));
  }

  getAllActuators(): Observable<Actuator[]> {
    return this.http.get<Actuator[]>(this.adresses.getAllActuatorsDetails());
  }
  getAllActuatorsForDevice(deviceId: string): Observable<Actuator[]> {
    return this.http.get<Actuator[]>(this.adresses.getAllActuatorsForDevice(deviceId));
  }

  getActiveActuatorsIds(): Observable<string[]> {
    return this.http.get<string[]>(this.adresses.getActiveActuatorsIds());
  }
  getActuatorMetadatas(id: string): Observable<Metadata[]> {
    return this.http.get<Metadata[]>(this.adresses.getActuatorMetdatas(id));
  }
  postActuatorMetadata(metadata: ApiMetadataConnector): void {
    this.sendMetadata('actuator', metadata).subscribe();
  }

  postSensorMetadata(metadata: ApiMetadataConnector): void {
    this.sendMetadata('sensor', metadata).subscribe();
  }

  postDeviceMetadata(metadata: ApiMetadataConnector): void {
    this.sendMetadata('device', metadata).subscribe();
  }

  /** Adds or updates metadata on a device, sensor or actuator; errors when the server refuses it. */
  sendMetadata(kind: MetadataTargetKind, metadata: ApiMetadataConnector): Observable<unknown> {
    const url = kind === 'device' ? this.adresses.postDeviceMetadata()
      : kind === 'sensor' ? this.adresses.postSensorMetadata()
      : this.adresses.postActuatorMetadata();
    this.messenger.addMessage("Sending metadata {" + JSON.stringify(metadata) + "} to " + url);
    return this.http.post(url, metadata, this.httpOptions);
  }

  getMetadataOf(kind: MetadataTargetKind, id: string): Observable<Metadata[]> {
    return kind === 'device' ? this.getDeviceMetadata(id)
      : kind === 'sensor' ? this.getSensorMetadatas(id)
      : this.getActuatorMetadatas(id);
  }

  getSensorMetadatas(id: string): Observable<Metadata[]> {
    return this.http.get<Metadata[]>(this.adresses.getSensorMetdatas(id));
  }
  getAllSensors(): Observable<Sensor[]> {
    return this.http.get<Sensor[]>(this.adresses.getAllSensorsDetails());
  }

  getAllSensorsForDevice(deviceId: string): Observable<Sensor[]> {
    return this.http.get<Sensor[]>(this.adresses.getAllSensorsForDevice(deviceId));
  }

  getActiveSensors(): Observable<string[]> {
    return this.http.get<string[]>(this.adresses.getActiveSensorIds());
  }

  getSensorDetail(id: string): Observable<Sensor> {
    return this.http.get<Sensor>(this.adresses.getSensorDetail(id));
  }

  getActuatorDetail(id: string): Observable<Actuator> {
    return this.http.get<Actuator>(this.adresses.getActuatorDetail(id));
  }

  getDevice(id: string): Observable<Device> {
    return this.http.get<Device>(this.adresses.getDeviceDetail(id));
  }

  getAllDevices(): Observable<Device[]> {
    return this.http.get<Device[]>(this.adresses.getAllDevices());
  }


  getSensorValues(id: string): Observable<BaseInputType[]> {
    //this.messenger.addMessage("Requesting values: "+ this.adresses.getSensorValues(id));
    return this.http.get<BaseInputType[]>(this.adresses.getSensorValues(id));
  }

  getLatestSensorValue(id: string): Observable<BaseInputType> {
    //this.messenger.addMessage("Requesting latest for sensor: "+ this.adresses.getLatestSensorValue(id));
    return this.http.get<BaseInputType>(this.adresses.getLatestSensorValue(id));
  }

  postSensor(value: Sensor): void {
    this.http.post(this.adresses.postSensor(), value, this.httpOptions).subscribe();
    this.messenger.addMessage("Registered sensor {" + JSON.stringify(value) + "} at " + this.adresses.postSensor());
  }

  postDevice(value: Device): Observable<Object> {
    this.messenger.addMessage("Registered device {" + JSON.stringify(value) + "} at " + this.adresses.postDevice());
    return this.http.post(this.adresses.postDevice(), value, this.httpOptions)
  }

  getAllMetadata(): Observable<ApiMetadata[]> {
    return this.http.get<ApiMetadata[]>(this.adresses.getAllMetadata());
  }

  getDeviceMetadata(deviceId: string): Observable<Metadata[]> {
    return this.http.get<Metadata[]>(this.adresses.getDeviceMetdatas(deviceId));
  }

  /** Creates a new kind of metadata; completes once the server stored it. */
  postMetadata(metadata: ApiMetadata): Observable<unknown> {
    this.messenger.addMessage("Creating new metadata {" + JSON.stringify(metadata) + "} at " + this.adresses.postMetadata());
    return this.http.post(this.adresses.postMetadata(), metadata, this.httpOptions);
  }

  getUserId(userMail: string): Observable<string> {
    return this.http.get<string>(this.adresses.getUserId(userMail));
  }

  getDasboards(userId: string) : Observable<DashboardApi[]> {
    return this.http.get<DashboardApi[]>(this.adresses.getDashboards(userId));
  }

  getDashboard(dashboardId: string) : Observable<DashboardApi>{
    return this.http.get<DashboardApi>(this.adresses.getDashboard(dashboardId));
  }

  addDashboard(dashboard: AddDashboardApi) : Observable<DashboardApi>{
    return this.http.post<DashboardApi>(this.adresses.addDashboard(),dashboard, this.httpOptions);
  } 

  editDashboard(dashboardId: string, dashboard: EditDashboardApi)
  {
    this.http.put(this.adresses.getDashboard(dashboardId), dashboard, this.httpOptions).subscribe();
  }

  addDashboardDevice(dashboardId: string, device: AddDashboardDeviceApi) : Observable<string>{
    return this.http.post<string>(this.adresses.addDashboardDevice(dashboardId),device, this.httpOptions);
  }

  editDasboardDevice(dashboardId: string, device: EditDashboardDeviceApi){
    return this.http.put(this.adresses.addDashboardDevice(dashboardId),device, this.httpOptions).subscribe();
  }

  dashboardMapUrl(dashboardId: string, version: number): string {
    return this.adresses.dashboardMap(dashboardId) + "?v=" + version;
  }

  // Multipart upload - no JSON content type, the browser sets the boundary itself.
  uploadDashboardMap(dashboardId: string, file: File): Observable<number> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.put<number>(this.adresses.dashboardMap(dashboardId), form);
  }

  removeDashboardMap(dashboardId: string): Observable<unknown> {
    return this.http.delete(this.adresses.dashboardMap(dashboardId));
  }

  removeDashboardDevice(dashboardId: string, deviceid: string){
    return this.http.delete(this.adresses.removeDashboardDevice(dashboardId, deviceid)).subscribe();
  }

  /** Removes one metadata connector (the id of a Metadata row, not of its type). */
  removeMetadata(id: string): Observable<unknown> {
    return this.http.delete(this.adresses.deleteMetadata(id));
  }

  register(id: string, name: string): void {
    this.postDevice(this.ocs.createDevice(id, name)).subscribe(() => {
      this.http.get<any>(this.adresses.subscribeToAll(id)).subscribe();
      this.postSensor(this.ocs.createSensor(id));
      this.getAllMetadata().subscribe(x => {
        let metadataId = x.find(f => f.name == "Visible")?.id;
        if (metadataId) {
          this.postSensorMetadata(this.ocs.createMetadataToHideThis(metadataId));
        }
      })
      this.messenger.addMessage("Registered everything");
      this.isRegistered = true;
    });
  }
}
