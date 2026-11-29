import { Overlay } from '@angular/cdk/overlay';
import { Component, Input, OnInit, Output, ViewContainerRef, EventEmitter } from '@angular/core';
import { Actuator } from 'src/models/actuator';
import { IOType } from 'src/models/IOType';
import { Metadata } from 'src/models/metadata';
import { Device } from 'src/models/thing';
import { UiActuator } from 'src/models/UiActuator';
import { UiIcon, UiValue } from 'src/models/UiCube';
import { BEFetcherService } from '../befetcher.service';
import { MessagesService } from '../messages.service';
import { OutputCreatorService } from '../output-creator.service';
import { WebsocketService } from '../websocket.service';
import { DashboardParams } from 'src/models/Dashboard/DashboardParams';
import { Router } from '@angular/router';


@Component({
  selector: 'app-actuator-cube',
  templateUrl: './actuator-cube.component.html',
  styleUrls: ['./actuator-cube.component.css']
})
export class ActuatorCubeComponent implements OnInit {

  @Input() actuatorId?: {id: string, visible: boolean, preloaded?: UiActuator};
  @Input() params?: DashboardParams;
  public actuator?: Actuator;
  public device?: Device;
  public latestVal?: UiValue;
  public showName?: string = undefined;
  public icons: UiIcon[] = [];
  iotype: number = IOType.Undefined;
  stringvalue: string = "";
  numericvalue: number | undefined = undefined;
  metadatas: Metadata[] = [];
  maxValue: number = 0;
  minValue: number = 0;
  metadataValue: number = 0;

  // Cover: this actuator drives "up", coverDownActuatorId drives "down" (CoverDown metadata).
  private static readonly CoverDownMetadataId = "0549250b-9e19-4c31-8d0f-ef6143eafdaa";
  coverDownActuatorId?: string;
  coverDownSensorId?: string;
  coverDownVal?: UiValue;

  constructor(public messenger: MessagesService, private websocketService: WebsocketService, private be: BEFetcherService, public overlay: Overlay, public viewContainerRef: ViewContainerRef, private output: OutputCreatorService, private router: Router  ){}

  ngOnInit(): void {
    this.refreshActualStatus();
  }

  HandleIncomingValue(msg: any) : void{
    var id = msg.sourceId;
    if(id && this.actuator?.sensorId && id == this.actuator?.sensorId){
      this.messenger.addMessage("Got value from ws:");
      this.setLatestVal(msg, "websocket");
    }
    if (id && this.coverDownSensorId && id == this.coverDownSensorId) {
      this.coverDownVal = msg;
    }
  }

  setLatestVal(val: UiValue, soruce: string){
    this.latestVal = val ?? undefined;
    console.warn(this.latestVal?.numericValue + " from " + soruce);
  }

  refreshActualStatus() {
    if (!this.actuatorId) return;
    const id = this.actuatorId.id;

    if (this.actuatorId.preloaded) {
      this.initFromPreloaded(this.actuatorId.preloaded);
      return;
    }

    this.initFromHttp(id);
  }

  private initFromPreloaded(preloaded: UiActuator): void {
    // The UI service already parsed the IOType metadata and resolved name/visibility/icons.
    this.actuator = {
      id: preloaded.id,
      name: preloaded.name,
      sourceDeviceId: preloaded.deviceId,
      sensorId: preloaded.sensorId,
      metadata: [],
    } as Actuator;

    this.device = { id: preloaded.deviceId, name: preloaded.deviceName } as Device;
    this.icons = preloaded.icons ?? [];
    this.iotype = preloaded.ioType;
    this.minValue = preloaded.minValue;
    this.maxValue = preloaded.maxValue;
    this.metadataValue = preloaded.metadataValue;
    this.showName = preloaded.showName ?? undefined;
    this.coverDownActuatorId = preloaded.coverDownActuatorId ?? undefined;
    this.coverDownSensorId = preloaded.coverDownSensorId ?? undefined;
    this.coverDownVal = preloaded.coverDownLatest ?? undefined;
    if (this.actuatorId) {
      this.actuatorId.visible = preloaded.visible;
    }

    if (preloaded.latest) {
      this.setLatestVal(preloaded.latest, "preloaded");
    }

    this.websocketService.receivedMessages.subscribe(msg => {
      this.HandleIncomingValue(msg);
    });
  }

  private initFromHttp(id: string): void {
    this.be.getActuatorMetadatas(id).subscribe(x => {
      this.metadatas = x;
      this.icons = x.map(m => ({ name: m.name, stringValue: m.stringValue }));
      this.processMetadata();
    });

    this.be.getActuatorDetail(id).subscribe(x => {
      this.actuator = x;
      this.websocketService.receivedMessages.subscribe(msg => {
        this.HandleIncomingValue(msg);
      });
      if (!this.latestVal) {
        this.be.getLatestSensorValue(this.actuator.sensorId).subscribe(x => this.setLatestVal(x, "latestSensorValue"));
      }
      if (this.actuator.sourceDeviceId) {
        this.be.getDevice(this.actuator.sourceDeviceId).subscribe(x => this.device = x);
      }
    });

    if (this.latestVal) {
      this.stringvalue = this.latestVal.stringValue;
      this.numericvalue = this.latestVal.numericValue ?? undefined;
    }
  }

  cubeClick() {
    this.refreshActualStatus();
  }

  onButtonClick() {
    this.sendn(this.latestVal?.stringValue ?? this.stringvalue, this.maxValue);
  }

  offbuttonClick() {
    this.sendn(this.latestVal?.stringValue ?? this.stringvalue, this.minValue);
  }

  onSliderChange(value: string) {
    this.numericvalue = Number(value);
    this.sendn(this.stringvalue, Number(value));
  }

  onCCT(value: string){
    this.sendn(value, this.latestVal?.numericValue?? 0);
  }

  triggerButtonClick(){
    this.sendn("", this.metadataValue);
  }

  onColorChange(stringvalue: string){
    this.stringvalue = stringvalue;
    this.sendn(this.stringvalue, this.maxValue);
  }

  sendn(stringValue: string, numericValue: number): void {
    if (this.actuator) {
      this.sendTo(this.actuator.id, stringValue, numericValue);
    }
  }

  private sendTo(actuatorId: string, stringValue: string, numericValue: number): void {
    let action = this.output.createBaseAction(actuatorId, numericValue, stringValue, "");
    this.websocketService.SendMessage(action);
  }

  // Cover: a direction holds until STOP or the opposite direction is pressed - that one zeroes the old
  // direction first, so two relays never run against each other.
  private get coverRunValue(): number {
    return this.maxValue > this.minValue ? this.maxValue : 100;
  }

  get coverDirection(): 'up' | 'down' | 'stopped' {
    if ((this.latestVal?.numericValue ?? this.minValue) > this.minValue) return 'up';
    if ((this.coverDownVal?.numericValue ?? this.minValue) > this.minValue) return 'down';
    return 'stopped';
  }

  coverUp() {
    if (!this.actuator) return;
    if (this.coverDownActuatorId) this.sendTo(this.coverDownActuatorId, "", this.minValue);
    this.sendTo(this.actuator.id, "", this.coverRunValue);
  }

  coverDown() {
    if (!this.actuator || !this.coverDownActuatorId) return;
    this.sendTo(this.actuator.id, "", this.minValue);
    this.sendTo(this.coverDownActuatorId, "", this.coverRunValue);
  }

  coverStop() {
    if (!this.actuator) return;
    this.sendTo(this.actuator.id, "", this.minValue);
    if (this.coverDownActuatorId) this.sendTo(this.coverDownActuatorId, "", this.minValue);
  }

  send(stringvalue: string, numericValue: string): void {
    var number = Number(numericValue);
    this.sendn(stringvalue, number);
  }

  SourceClick(){
    this.router.navigate(['/device/'+ this.actuator?.sourceDeviceId])
  }

  processMetadata() {
    var typeMetadata = this.metadatas.find(x => x.name === "IOType");
    if (typeMetadata) {
      this.iotype = IOType[typeMetadata.stringValue as keyof typeof IOType];
      this.minValue = typeMetadata.minVal;
      this.maxValue = typeMetadata.maxVal;
      this.metadataValue = typeMetadata.numericValue;
    }
    var visibilityMetadata = this.metadatas.find(x => x.name === "Visible");
    if(visibilityMetadata && this.actuatorId){
      this.actuatorId.visible = visibilityMetadata.numericValue > 0;
    }

    var nameMetadata = this.metadatas.find(x => x.name === "Name");
    if (nameMetadata) {
      this.showName = nameMetadata.stringValue;
    }

    var coverDownMetadata = this.metadatas.find(x => x.metadataId === ActuatorCubeComponent.CoverDownMetadataId || x.name === "CoverDown");
    if (this.iotype === IOType.Cover && coverDownMetadata?.stringValue) {
      this.coverDownActuatorId = coverDownMetadata.stringValue;
      this.be.getActuatorDetail(coverDownMetadata.stringValue).subscribe(down => {
        this.coverDownSensorId = down.sensorId;
        this.be.getLatestSensorValue(down.sensorId).subscribe(v => this.coverDownVal = v);
      });
    }
  }
}
