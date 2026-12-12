import { Component, OnInit, ChangeDetectionStrategy } from '@angular/core';
import { UntypedFormControl } from '@angular/forms';
import { MatSelectionListChange } from '@angular/material/list';
import { ApiMetadata, ApiMetadataConnector, Metadata, MetadataTargetKind } from 'src/models/metadata';
import { DeviceSelector } from 'src/models/thing';
import { BEFetcherService } from '../befetcher.service';

@Component({
    selector: 'app-metadata',
    templateUrl: './metadata.component.html',
    styleUrls: ['./metadata.component.css'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class MetadataComponent implements OnInit {
  // DeviceSelector.type: 1 actuator, 2 sensor, 3 device.
  private static readonly kinds: Record<number, MetadataTargetKind> = { 1: 'actuator', 2: 'sensor', 3: 'device' };

  formControlObj: UntypedFormControl = new UntypedFormControl();
  supportedDevices: DeviceSelector[] = [];
  selectedDeviceId?: string;
  selectedMetadata?: Metadata;
  metadatas: Metadata[] = [];
  availableMetadata: ApiMetadata[] = [];
  exclusive: boolean = false;

  constructor(private beFetcher: BEFetcherService) { }

  ngOnInit(): void {
    this.beFetcher.getAllActuators().subscribe(x => x.forEach(device => {
      this.supportedDevices.push({ name: "Act: " + device.name, id: device.id, type: 1 });
    }));
    this.beFetcher.getAllSensors().subscribe(x => x.forEach(device => {
      this.supportedDevices.push({ name: "Sensor: " + device.name, id: device.id, type: 2 });
    }));
    this.beFetcher.getAllDevices().subscribe(devices => devices.forEach(device => {
      this.supportedDevices.push({ name: "Device: " + device.name, id: device.id, type: 3 });
    }));
    this.reloadMetadata();
  }

  reloadMetadata() {
    this.beFetcher.getAllMetadata().subscribe(x => {
      this.availableMetadata = x;
      this.formControlObj.setValue(this.availableMetadata[0]?.id ?? null);
    });
  }

  public selChange(e: MatSelectionListChange) {
    let selection = e.options[0].value;
    this.selectedMetadata = this.metadatas.find(x => x.metadataId === selection);
    this.formControlObj.setValue(this.selectedMetadata?.metadataId);
  }

  private get selectedDevice(): DeviceSelector | undefined {
    return this.selectedDeviceId ? this.supportedDevices.find(x => x.id == this.selectedDeviceId) : undefined;
  }

  selectDevice() {
    const device = this.selectedDevice;
    if (device) {
      this.beFetcher.getMetadataOf(MetadataComponent.kinds[device.type], device.id).subscribe(x => this.metadatas = x);
    }
  }

  compareCategoryObjects(object1: any, object2: any) {
    return object1 && object2 && object1 === object2;
  }

  updateMetadata(numericValue: string, stringValue: string, minVal: string, maxVal: string) {
    const metadataId = this.formControlObj.value;
    const selectedMetadata = this.availableMetadata.find(x => x.id == metadataId);
    const device = this.selectedDevice;
    if (!selectedMetadata || !device) {
      return;
    }

    const connector: ApiMetadataConnector = {
      name: selectedMetadata.name, metadataId: selectedMetadata.id, numericValue: Number(numericValue), stringValue: stringValue,
      minVal: Number(minVal), maxVal: Number(maxVal), unit: "", deviceId: device.id, typeValue: 0
    };
    // The list is read again once the server has stored the change, not after a guessed delay.
    this.beFetcher.sendMetadata(MetadataComponent.kinds[device.type], connector).subscribe({
      next: () => this.selectDevice(),
      error: () => this.selectDevice(),
    });
  }

  createMetadata(name: string) {
    this.beFetcher.postMetadata({ id: "00000000-0000-0000-0000-000000000000", name: name, exclusive: this.exclusive })
      .subscribe(() => this.reloadMetadata());
  }
}
