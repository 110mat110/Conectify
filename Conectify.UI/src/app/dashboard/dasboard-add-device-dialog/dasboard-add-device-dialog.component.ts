import { Inject, Input, ChangeDetectionStrategy } from '@angular/core';
import { Component, OnInit } from '@angular/core';
import { MAT_DIALOG_DATA, MatDialog, MatDialogRef } from '@angular/material/dialog';
import { BEFetcherService } from 'src/app/befetcher.service';
import { SelectDestinationActuatorOverlayComponent } from 'src/app/select-destination-actuator-overlay/select-destination-actuator-overlay.component';
import { SelectInputSensorOverlayComponent } from 'src/app/select-input-sensor-overlay/select-input-sensor-overlay.component';
import { DashboardApi, DashboardType } from 'src/models/Dashboard/DashboardApi';
import { DashboardParams } from 'src/models/Dashboard/DashboardParams';
import { Sensor } from 'src/models/sensor';
import { EditDashboardApi } from 'src/models/Dashboard/addDashboardApi';

@Component({
    selector: 'app-dasboard-add-device-dialog',
    templateUrl: './dasboard-add-device-dialog.component.html',
    styleUrls: ['./dasboard-add-device-dialog.component.css'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class DasboardAddDeviceDialogComponent implements OnInit {
  constructor(private beFetcher: BEFetcherService, @Inject(MAT_DIALOG_DATA) public data: {dashboard: DashboardApi, params: DashboardParams},public dialog: MatDialog, private thisDialogRef: MatDialogRef<DasboardAddDeviceDialogComponent>) { }

  ngOnInit(): void {
  }

  readonly types = [
    { type: DashboardType.Basic, icon: 'dashboard', label: 'Basic' },
    { type: DashboardType.Grid, icon: 'grid_view', label: 'Grid' },
    { type: DashboardType.Map, icon: 'map', label: 'Map' },
  ];

  mapUploading = false;
  mapError?: string;

  get isMap(): boolean {
    return this.data.dashboard.type === DashboardType.Map;
  }

  setType(type: DashboardType) {
    if (this.data.dashboard.type === type) return;
    this.data.dashboard.type = type;
    this.save();
  }

  onMapSelected(input: HTMLInputElement) {
    const file = input.files?.[0];
    input.value = '';
    if (!file) return;

    if (!file.type.startsWith('image/')) {
      this.mapError = 'Map must be an image';
      return;
    }

    this.mapError = undefined;
    this.mapUploading = true;
    this.beFetcher.uploadDashboardMap(this.data.dashboard.id, file).subscribe({
      next: version => {
        this.data.dashboard.mapVersion = version;
        this.mapUploading = false;
      },
      error: err => {
        this.mapError = typeof err?.error === 'string' ? err.error : 'Upload failed';
        this.mapUploading = false;
      },
    });
  }

  removeMap() {
    this.beFetcher.removeDashboardMap(this.data.dashboard.id).subscribe(() => this.data.dashboard.mapVersion = null);
  }

  save(){
    this.beFetcher.editDashboard(this.data.dashboard.id, {name: this.data.dashboard.name, background: this.data.dashboard.background, type: this.data.dashboard.type})
  }

  sensor(){
    const dialogRef = this.dialog.open(SelectInputSensorOverlayComponent, {
      width: '50%',
      height: '100%',
      restoreFocus: false,
                data: {
      multiselect: true
    }
    });

    dialogRef.afterClosed().subscribe(result => {
      this.thisDialogRef.close({sensors:result});
    });
  }

  actuator(){
    const dialogRef = this.dialog.open(SelectDestinationActuatorOverlayComponent, {
      width: '50%',
      height: '100%',
      restoreFocus: false,
          data: {
      multiselect: true
    }
    });

    dialogRef.afterClosed().subscribe(result => {
      this.thisDialogRef.close({actuator:result});
    });
  }
}
