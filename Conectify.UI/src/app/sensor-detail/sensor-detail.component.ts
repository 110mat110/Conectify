import { Component, Inject, Input, OnInit, ChangeDetectionStrategy } from '@angular/core';
import { Sensor } from 'src/models/sensor';
import { BEFetcherService } from '../befetcher.service';
import { MessagesService } from '../messages.service';
import { MAT_DIALOG_DATA } from '@angular/material/dialog';
import { UiThreshold, UiValue } from 'src/models/UiCube';

@Component({
    selector: 'app-sensor-detail',
    templateUrl: './sensor-detail.component.html',
    styleUrls: ['./sensor-detail.component.css'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class SensorDetailComponent implements OnInit {

  chartOption: any;
  mapedValues: (string | number)[][] = [];
  public latestVal?: UiValue;
  public latestValTime?: string;
  defaultColor: string = "#4fc3f7";

  constructor(public messenger: MessagesService, private be: BEFetcherService, @Inject(MAT_DIALOG_DATA) public data: { sensor: Sensor, thresholds: UiThreshold[], latestVal?: UiValue }) { }

  ngOnInit(): void {
    if (this.data.sensor) {
      this.be.getSensorValues(this.data.sensor.id).subscribe(
        values => {
          if (values.length > 0) {
            let startOfGraph = new Date().getTime() - 86400000;
            let previousTick = startOfGraph;
            let previousValue = values[0].numericValue;
            values.forEach(value => {
              if (value.timeCreated > startOfGraph) {
                for (let i = previousTick; i < value.timeCreated; i = i + 10000) {
                  this.mapedValues.push([new Date(i).toLocaleTimeString(), previousValue]);
                }
                previousValue = value.numericValue;
                previousTick = value.timeCreated;
              }
            });
            let now = new Date().getTime();
            for (let i = previousTick; i <= now; i = i + 10000) {
              this.mapedValues.push([new Date(i).toLocaleTimeString(), previousValue]);
            }
            this.setOptions();
          }
        });
      if (this.data.latestVal) {
        this.latestVal = this.data.latestVal;
        this.latestValTime = new Date(this.data.latestVal.timeCreated).toLocaleTimeString();
      } else {
        this.be.getLatestSensorValue(this.data.sensor.id).subscribe(x => {
          this.latestVal = x;
          this.latestValTime = new Date(x.timeCreated).toLocaleTimeString();
          this.setOptions();
        });
      }
    }
  }

  setOptions() {
    const distanceFromEdge = 50;

    let thresholdPieces = this.data.thresholds
      .map(t => ({
        gt: t.min,
        lte: t.max,
        color: t.color
      }));
    if (thresholdPieces.length == 0) {
      thresholdPieces.push({ gt: -10000, lte: -9000, color: this.defaultColor })
    }

    this.chartOption = {
      outerWidth: window.innerWidth - 2 * distanceFromEdge,
      xAxis: {
        type: 'category',
        valueType: 'DateTime',
        autoTick: 'true'
      },
      tooltip: {
        trigger: 'axis'
      },
      yAxis: {
        type: 'value',
        axisLabel: {
          formatter: '{value}' + this.latestVal?.unit
        },
        axisPointer: {
          snap: true
        }
      },
      series: [{
        data: this.mapedValues,
        type: 'line',
        symbolKeepAspect: false,
      }],
      visualMap: {
        show: false,
        ...(thresholdPieces.length > 0 ? { pieces: thresholdPieces } : {}),
        outOfRange: {
          color: this.defaultColor
        }

      }
    }
  }
}
