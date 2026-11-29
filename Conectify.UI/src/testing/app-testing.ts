import { Provider } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { AppModule } from 'src/app/app.module';

/**
 * TestBed with the whole AppModule (all components, Material, forms, echarts, router), so a spec
 * lists only what is specific to the component under test.
 *
 * HTTP is answered by HttpTestingController: a spec never reaches the backend from environment.ts.
 */
export function configureAppTestBed(options: { dialogData?: unknown; providers?: Provider[] } = {}): Promise<void> {
  return TestBed.configureTestingModule({
    imports: [AppModule],
    providers: [
      provideHttpClientTesting(),
      { provide: MAT_DIALOG_DATA, useValue: options.dialogData ?? {} },
      { provide: MatDialogRef, useValue: { close: () => {} } },
      ...(options.providers ?? []),
    ],
  }).compileComponents();
}
