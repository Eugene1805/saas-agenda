# AGENDA-BI-01 — Contrato de Métricas de Actividad de Agenda (BI-D02)

## Operación

- **Ruta HTTP:** `GET /v1/metrics/platform/activity`
- **Rol permitido:** `SUPER_ADMIN` global (sin claim `tenant_id` en el JWT).
- **Contexto de tenant:** Global. Tokens `SUPER_ADMIN` con `tenant_id` son rechazados con `401`. Roles clínicos son rechazados con `403 FORBIDDEN_METRICS_ROLE`.
- **Parámetros opcionales:** `fromDateGmt6` y `toDateGmt6` (`yyyy-MM-dd`, `fromDateGmt6 <= toDateGmt6`).
- **Identificador de KPI (`kpiKey`):** `APPOINTMENT_ACTIVITY`.
- **Unidad de medida:** Conteo entero de citas (`int`).
- **Compatibilidad clínica:** `GET /v1/metrics/clinic/activity` (`AGENDA_ACTIVITY`) conserva su contrato y esquema exacto (`KpiEnvelopeDto`).

## Semántica Temporal

- Las fechas `fromDateGmt6` y `toDateGmt6` se convierten a límites UTC semiabiertos `[StartUtc, EndExclusiveUtc)` en offset fijo GMT-6 (`06:00:00Z` a `06:00:00Z` del día siguiente).
- El filtro se aplica exclusivamente sobre `Appointment.ScheduledStartUtc`, clasificando cada cita por su estado actual (`PROGRAMADA`, `CONFIRMADA`, `EN_CURSO`, `COMPLETADA`, `CANCELADA`, `NO_ASISTIO`). No se reinterpreta como historial de transiciones.
- `evaluatedAtGmt6`: instante de evaluación en formato `yyyy-MM-ddTHH:mm:ss-06:00`.

## Cobertura Explícita (`coverage`)

- **Universo descubrible:** `ITenantConnectionResolver.ListConfiguredTenantIds()`.
- **`coverage.source`:** `CONFIGURED_TENANT_DATABASES`.
- **`coverage.isAuthoritativeGlobal`:** `false`.
- **`coverage.coveredTenantIds`:** UUIDs consultados correctamente (en orden ascendente), incluidos en `data.byTenant` incluso cuando su total sea `0`.
- **`coverage.unavailableTenantIds`:** UUIDs cuya base falló `VerifyBoundTenantAsync` (solo lectura sin migraciones) o conectividad.
- Si `configuredTenantCount == 0` o `unavailableTenantIds.Count > 0`, responde `200 OK` con `status = "UNAVAILABLE"` y `data = null`.
- La suma por estado y total de `data.byTenant[]` coincide exactamente con `data.total` y `data.byStatus`.

## Compatibilidad Real y Cambios de Comportamiento (vs. `6cf2b54c`)

Este cambio **no es exclusivamente aditivo** en el comportamiento ante errores de plataforma:

1. **Indisponibilidad de base configurada (`HTTP 503` -> `HTTP 200` `UNAVAILABLE`):**
   - **Antes (`6cf2b54c`):** `EfAppointmentRepository.CountByStatusAsync` propagaba `TenantDatabaseUnavailableException` hacia `TenantDatabaseExceptionHandler`, devolviendo `HTTP 503` `ProblemDetails`.
   - **Ahora:** `CountPlatformByTenantAndStatusAsync` captura `TenantDatabaseUnavailableException` por clínica, registra warning estructurado, agrega el UUID a `coverage.unavailableTenantIds`, continúa evaluando las demás bases configuradas y devuelve `HTTP 200` con `status = "UNAVAILABLE"`, `data = null`, `reason = "ONE_OR_MORE_TENANT_DATABASES_UNAVAILABLE"` y `coverage` completa.
2. **Cero bases configuradas (`AVAILABLE (0)` -> `UNAVAILABLE`):**
   - **Antes (`6cf2b54c`):** con 0 bases configuradas devolvía `status = "AVAILABLE"` y `data.total = 0`.
   - **Ahora:** devuelve `HTTP 200` con `status = "UNAVAILABLE"`, `data = null` y `reason = "NO_CONFIGURED_TENANT_DATABASES"`, evitando confundir ausencia de configuración con un cero real.
3. **Nulabilidad de `data`:** `PlatformKpiEnvelopeDto.Data` pasa a ser anulable (`PlatformAppointmentActivityDataDto?`), alineado con el envelope uniforme de BI (`data = null` siempre que `status != "AVAILABLE"`).
4. **Consumidores locales inspeccionados:**
   - `Vital.Agenda.postman_collection.json` (ítem 24) solo valida el escenario `AVAILABLE` y accede a `body.data.byStatus` después de validar `status === 'AVAILABLE'`.
   - `saas-business-intelligence` aún no tiene cliente HTTP para Agenda.
   - `Vital` (`src/services/agendaClient.ts:133-143` y `PlatformBiPage.tsx:51-68`): en tiempo de ejecución `KpiCard.tsx:39` ya protege `envelope.status === 'AVAILABLE' && envelope.data !== null`, pero el tipo TypeScript `AgendaMetricsEnvelopeDto` sigue declarando `status: 'AVAILABLE'` y `data` no anulable sin `reason`. Propuesta mínima para `Vital` (fuera de este alcance): ampliar `AgendaMetricsEnvelopeDto` con `status: 'AVAILABLE' | 'UNAVAILABLE' | 'NOT_APPLICABLE'`, `data: ... | null` y `reason?: string | null`, y reenviar `dto.reason` en `PlatformBiPage.tsx`.
5. **Limitación de aprovisionamiento:** `TenantConnectionResolver` y `AgendaDbInitializer` solo conocen `TenantDatabases:SecretsDirectory` y `TenantDatabases:Connections`. No distinguen entre una clínica legítimamente excluida (p. ej. `PENDIENTE_ADMIN` sin aprovisionar) y una clínica esperada cuya entrada de secreto/conexión falte. Por ello `coverage.source = "CONFIGURED_TENANT_DATABASES"` y `coverage.isAuthoritativeGlobal = false`; la conciliación global corresponde a BI contra `saas-platform`.

## Ejemplos JSON Sintéticos

### 1. `AVAILABLE` con datos

```json
{
  "kpiKey": "APPOINTMENT_ACTIVITY",
  "status": "AVAILABLE",
  "data": {
    "total": 3,
    "byStatus": {
      "PROGRAMADA": 1,
      "CONFIRMADA": 1,
      "EN_CURSO": 0,
      "COMPLETADA": 1,
      "CANCELADA": 0,
      "NO_ASISTIO": 0
    },
    "byTenant": [
      {
        "tenantId": "11111111-1111-1111-1111-111111111111",
        "total": 2,
        "byStatus": {
          "PROGRAMADA": 1,
          "CONFIRMADA": 1,
          "EN_CURSO": 0,
          "COMPLETADA": 0,
          "CANCELADA": 0,
          "NO_ASISTIO": 0
        }
      },
      {
        "tenantId": "22222222-2222-2222-2222-222222222222",
        "total": 1,
        "byStatus": {
          "PROGRAMADA": 0,
          "CONFIRMADA": 0,
          "EN_CURSO": 0,
          "COMPLETADA": 1,
          "CANCELADA": 0,
          "NO_ASISTIO": 0
        }
      }
    ]
  },
  "coverage": {
    "source": "CONFIGURED_TENANT_DATABASES",
    "isAuthoritativeGlobal": false,
    "configuredTenantCount": 2,
    "coveredTenantCount": 2,
    "coveredTenantIds": [
      "11111111-1111-1111-1111-111111111111",
      "22222222-2222-2222-2222-222222222222"
    ],
    "unavailableTenantIds": []
  },
  "evaluatedAtGmt6": "2026-12-02T20:00:00-06:00",
  "periodStartGmt6": "2026-11-01",
  "periodEndGmt6": "2026-11-30",
  "reason": null
}
```

### 2. `AVAILABLE` con cero real

```json
{
  "kpiKey": "APPOINTMENT_ACTIVITY",
  "status": "AVAILABLE",
  "data": {
    "total": 0,
    "byStatus": {
      "PROGRAMADA": 0,
      "CONFIRMADA": 0,
      "EN_CURSO": 0,
      "COMPLETADA": 0,
      "CANCELADA": 0,
      "NO_ASISTIO": 0
    },
    "byTenant": [
      {
        "tenantId": "11111111-1111-1111-1111-111111111111",
        "total": 0,
        "byStatus": {
          "PROGRAMADA": 0,
          "CONFIRMADA": 0,
          "EN_CURSO": 0,
          "COMPLETADA": 0,
          "CANCELADA": 0,
          "NO_ASISTIO": 0
        }
      }
    ]
  },
  "coverage": {
    "source": "CONFIGURED_TENANT_DATABASES",
    "isAuthoritativeGlobal": false,
    "configuredTenantCount": 1,
    "coveredTenantCount": 1,
    "coveredTenantIds": [
      "11111111-1111-1111-1111-111111111111"
    ],
    "unavailableTenantIds": []
  },
  "evaluatedAtGmt6": "2026-12-02T20:00:00-06:00",
  "periodStartGmt6": "2025-01-01",
  "periodEndGmt6": "2025-01-31",
  "reason": null
}
```

### 3. `UNAVAILABLE` por cobertura incompleta / base indisponible

```json
{
  "kpiKey": "APPOINTMENT_ACTIVITY",
  "status": "UNAVAILABLE",
  "data": null,
  "coverage": {
    "source": "CONFIGURED_TENANT_DATABASES",
    "isAuthoritativeGlobal": false,
    "configuredTenantCount": 2,
    "coveredTenantCount": 1,
    "coveredTenantIds": [
      "11111111-1111-1111-1111-111111111111"
    ],
    "unavailableTenantIds": [
      "33333333-3333-3333-3333-333333333333"
    ]
  },
  "evaluatedAtGmt6": "2026-12-02T20:00:00-06:00",
  "periodStartGmt6": null,
  "periodEndGmt6": null,
  "reason": "ONE_OR_MORE_TENANT_DATABASES_UNAVAILABLE"
}
```
