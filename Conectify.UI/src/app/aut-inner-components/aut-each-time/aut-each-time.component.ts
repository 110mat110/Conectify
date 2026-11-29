import { Component, OnInit, ChangeDetectionStrategy } from '@angular/core';

@Component({
    selector: 'app-aut-each-time',
    templateUrl: './aut-each-time.component.html',
    styleUrls: ['./aut-each-time.component.css'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class AutEachTimeComponent implements OnInit {

  constructor() { }

  ngOnInit(): void {
  }

}
