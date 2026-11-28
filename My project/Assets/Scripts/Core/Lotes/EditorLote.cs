using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Composta.Core.Campo;
using Composta.Core.Seguridad;

namespace Composta.Core.Lotes
{
    public sealed class ResultadoEdicion
    {
        public bool Exito { get; private set; }
        public string Mensaje { get; private set; }
        public string IdEntidad { get; private set; }
        public bool SinCambios { get; private set; }

        public static ResultadoEdicion Ok(string mensaje, string id = null, bool sinCambios = false)
            => new ResultadoEdicion { Exito = true, Mensaje = mensaje, IdEntidad = id, SinCambios = sinCambios };
        public static ResultadoEdicion Error(string mensaje) => new ResultadoEdicion { Exito = false, Mensaje = mensaje };
    }

    // Fecha de una medición escrita a mano. Vacía = ahora. Se interpreta en la zona horaria del dispositivo
    // (con su horario de verano en esa fecha, no el de hoy).
    public static class ValidadorFechaMedicion
    {
        public static readonly TimeSpan ToleranciaFuturo = TimeSpan.FromMinutes(5);   // relojes ligeramente desfasados
        public static readonly TimeSpan VentanaDuplicado = TimeSpan.FromHours(1);
        public const int DiasMaximosAtras = 365;
        public const string FormatoVisible = "dd/MM/yyyy HH:mm";
        static readonly CultureInfo C = CultureInfo.InvariantCulture;
        static readonly string[] FormatosConHora = { "d/M/yyyy H:mm", "d-M-yyyy H:mm", "yyyy-M-d H:mm", "d/M/yy H:mm" };
        static readonly string[] FormatosSinHora = { "d/M/yyyy", "d-M-yyyy", "yyyy-M-d", "d/M/yy" };

        public static bool Validar(string texto, TimeZoneInfo zona, DateTime ahoraUtc, out DateTime fechaUtc, out string error)
        {
            error = null;
            fechaUtc = ahoraUtc;
            zona = zona ?? TimeZoneInfo.Utc;
            string t = (texto ?? "").Trim();
            while (t.Contains("  ")) t = t.Replace("  ", " ");
            if (t.Length == 0) return true;

            DateTime local;
            if (DateTime.TryParseExact(t, FormatosConHora, C, DateTimeStyles.None, out local)) { }
            else if (DateTime.TryParseExact(t, FormatosSinHora, C, DateTimeStyles.None, out local))
            {
                // Solo fecha: si es hoy se usa la hora actual; si es otro día, las 12:00 (evita saltos de día por zona horaria)
                var ahoraLocal = TimeZoneInfo.ConvertTimeFromUtc(ahoraUtc, zona);
                if (local.Date == ahoraLocal.Date) { fechaUtc = ahoraUtc; return ValidarUtc(fechaUtc, ahoraUtc, out error); }
                local = local.Date.AddHours(12);
            }
            else
            {
                error = "Fecha no válida. Usa el formato dd/mm/aaaa o dd/mm/aaaa hh:mm (por ejemplo 25/11/2026 09:30).";
                return false;
            }

            local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            if (zona.IsInvalidTime(local))
            {
                error = "Esa hora no existe en tu zona horaria (cambio al horario de verano). Escribe otra hora.";
                return false;
            }
            fechaUtc = TimeZoneInfo.ConvertTimeToUtc(local, zona);
            return ValidarUtc(fechaUtc, ahoraUtc, out error);
        }

        public static bool ValidarUtc(DateTime fechaUtc, DateTime ahoraUtc, out string error)
        {
            error = null;
            if (fechaUtc > ahoraUtc + ToleranciaFuturo) { error = "La fecha de la medición no puede ser futura."; return false; }
            if (fechaUtc < ahoraUtc.AddDays(-DiasMaximosAtras)) { error = "La fecha no puede ser de hace más de un año."; return false; }
            return true;
        }

        // Datos posibles pero dudosos: se avisan y la persona decide si guardar igual
        public static void Advertencias(Lote l, DateTime fechaUtc, string excluirId, TimeZoneInfo zona, List<string> advertencias)
        {
            if (l == null || advertencias == null) return;
            if (fechaUtc.Ticks < l.CreadoUtc - TimeSpan.TicksPerMinute)
                advertencias.Add($"La fecha es anterior a la creación del lote ({Formatear(l.CreadoUtc, zona)}). " +
                                 "Es correcto si la pila ya existía antes de registrarla en la app.");
            if (l.Informes == null) return;
            foreach (var r in l.Informes)
                if (r != null && r.Id != excluirId && Math.Abs(r.FechaUtc - fechaUtc.Ticks) < VentanaDuplicado.Ticks)
                {
                    advertencias.Add($"Ya hay una medición del {Formatear(r.FechaUtc, zona)}. Revisa que no la estés registrando dos veces.");
                    break;
                }
        }

        // Fechas vacías o fuera de rango (archivo editado a mano) se muestran como "—" en vez de romper la pantalla
        public static string Formatear(long fechaUtcTicks, TimeZoneInfo zona)
        {
            if (fechaUtcTicks <= TimeSpan.TicksPerDay || fechaUtcTicks >= DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay) return "—";
            try { return TimeZoneInfo.ConvertTimeFromUtc(new DateTime(fechaUtcTicks, DateTimeKind.Utc), zona ?? TimeZoneInfo.Utc).ToString(FormatoVisible, C); }
            catch (ArgumentException) { return "—"; }
        }
    }

    // Reglas para modificar un lote. Sin Unity ni disco: valida, aplica el cambio y lo anota en la auditoría.
    // Quien llama (GestorLotes) se encarga de permisos, de guardar y de deshacer si el guardado falla.
    public static class EditorLote
    {
        public const int NombreMax = 80;
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        // ---------------- Mediciones (Control Manual) ----------------
        public static ResultadoEdicion AgregarMedicion(Lote l, float t, float h, float p, string nota, DateTime fechaUtc,
                                                       string usuario, DateTime ahoraUtc)
        {
            var err = Comprobar(l, true) ?? ErrorMedicion(t, h, p, fechaUtc, ahoraUtc);
            if (err != null) return ResultadoEdicion.Error(err);
            var r = new InformeCampo
            {
                Id = Guid.NewGuid().ToString("N"),
                FechaUtc = fechaUtc.Ticks,
                RegistradoUtc = ahoraUtc.Ticks,
                Temperatura = Redondear(t, 1), Humedad = Redondear(h, 1), PesoKg = Redondear(p, 2),
                Nota = ValidadorAporte.LimpiarNota(nota),
                Usuario = usuario
            };
            l.Informes.Add(r);
            Anotar(l, AccionCambio.Creacion, EntidadCambio.Medicion, r.Id,
                   $"Medición del {Fecha(r.FechaUtc)}: {Num(r.Temperatura)} °C, {Num(r.Humedad)} %, {Num(r.PesoKg)} kg", usuario, ahoraUtc);
            return ResultadoEdicion.Ok("Medición guardada.", r.Id);
        }

        public static ResultadoEdicion EditarMedicion(Lote l, string id, float t, float h, float p, string nota, DateTime fechaUtc,
                                                      string usuario, DateTime ahoraUtc)
        {
            var err = Comprobar(l, true) ?? ErrorMedicion(t, h, p, fechaUtc, ahoraUtc);
            if (err != null) return ResultadoEdicion.Error(err);
            var r = l.Informes.Find(x => x != null && x.Id == id);
            if (r == null) return ResultadoEdicion.Error("La medición ya no existe.");

            t = Redondear(t, 1); h = Redondear(h, 1); p = Redondear(p, 2);
            nota = ValidadorAporte.LimpiarNota(nota);
            var cambios = new List<string>();
            if (r.FechaUtc / TimeSpan.TicksPerMinute != fechaUtc.Ticks / TimeSpan.TicksPerMinute)
                cambios.Add($"fecha {Fecha(r.FechaUtc)} → {Fecha(fechaUtc.Ticks)}");
            if (r.Temperatura != t) cambios.Add($"temperatura {Num(r.Temperatura)} → {Num(t)} °C");
            if (r.Humedad != h) cambios.Add($"humedad {Num(r.Humedad)} → {Num(h)} %");
            if (r.PesoKg != p) cambios.Add($"peso {Num(r.PesoKg)} → {Num(p)} kg");
            if ((r.Nota ?? "") != nota) cambios.Add("nota");
            if (cambios.Count == 0) return ResultadoEdicion.Ok("No había cambios que guardar.", r.Id, true);

            r.FechaUtc = fechaUtc.Ticks; r.Temperatura = t; r.Humedad = h; r.PesoKg = p; r.Nota = nota;
            r.EditadoPor = usuario; r.EditadoUtc = ahoraUtc.Ticks;
            Anotar(l, AccionCambio.Edicion, EntidadCambio.Medicion, r.Id, "Cambió " + string.Join(", ", cambios), usuario, ahoraUtc);
            return ResultadoEdicion.Ok("Medición actualizada.", r.Id);
        }

        public static ResultadoEdicion EliminarMedicion(Lote l, string id, string usuario, DateTime ahoraUtc)
        {
            var err = Comprobar(l, true);
            if (err != null) return ResultadoEdicion.Error(err);
            int i = l.Informes.FindIndex(x => x != null && x.Id == id);
            if (i < 0) return ResultadoEdicion.Error("La medición ya no existe.");
            var r = l.Informes[i];
            l.Informes.RemoveAt(i);
            Anotar(l, AccionCambio.Eliminacion, EntidadCambio.Medicion, r.Id,
                   $"Eliminó la medición del {Fecha(r.FechaUtc)} ({Num(r.Temperatura)} °C, {Num(r.Humedad)} %, {Num(r.PesoKg)} kg; registrada por {r.Usuario})",
                   usuario, ahoraUtc);
            return ResultadoEdicion.Ok("Medición eliminada.", r.Id);
        }

        // Medición inmediatamente anterior a una fecha (para detectar saltos raros al editar o registrar con fecha pasada)
        public static InformeCampo MedicionAnterior(Lote l, long fechaUtc, string excluirId)
        {
            InformeCampo mejor = null;
            if (l?.Informes == null) return null;
            foreach (var r in l.Informes)
                if (r != null && r.Id != excluirId && r.FechaUtc <= fechaUtc && (mejor == null || r.FechaUtc > mejor.FechaUtc)) mejor = r;
            return mejor;
        }

        // ---------------- Aportes (ambos modos) ----------------
        // La carga inicial es el primer aporte (lo que se puso al crear el lote): entra al balance igual que los demás.
        public static ResultadoEdicion AgregarAporte(Lote l, float kg, MaterialEspecifico material, float humedadPct, string nota,
                                                     DateTime fechaUtc, int tick, string usuario, DateTime ahoraUtc, bool cargaInicial = false)
        {
            var err = Comprobar(l, false) ?? ErrorAporte(kg, material, humedadPct, fechaUtc, ahoraUtc);
            if (err != null) return ResultadoEdicion.Error(err);
            if (l.BloqueadoMaduracion && !cargaInicial)
                return ResultadoEdicion.Error("El lote está en maduración y ya no admite aportaciones. Si fue un error, quita el bloqueo en «Lote».");
            if (cargaInicial && l.Aportes.Exists(x => x != null && x.EsCargaInicial))
                return ResultadoEdicion.Error("El lote ya tiene su carga inicial; corrígela en vez de agregar otra.");
            var d = Materiales.De(material);
            var ap = new Aporte
            {
                Id = Guid.NewGuid().ToString("N"), FechaUtc = fechaUtc.Ticks, Tick = tick,
                Kg = Redondear(kg, 2), Material = d.Grupo, Especifico = material, HumedadPct = humedadPct > 0f ? Redondear(humedadPct, 1) : 0f,
                EsCargaInicial = cargaInicial, Nota = ValidadorAporte.LimpiarNota(nota), Usuario = usuario
            };
            l.Aportes.Add(ap);
            Anotar(l, AccionCambio.Creacion, EntidadCambio.Aporte, ap.Id,
                   $"{(cargaInicial ? "Carga inicial" : "Aportación")} de {Num(ap.Kg)} kg de {d.Nombre.ToLowerInvariant()} ({Num(Materiales.HumedadDe(ap))} % de humedad), fecha {Fecha(ap.FechaUtc)}",
                   usuario, ahoraUtc);
            return ResultadoEdicion.Ok(string.Format(C, "{0} registrada: {1:0.##} kg de {2}.", cargaInicial ? "Carga inicial" : "Aportación",
                                                     ap.Kg, d.Nombre.ToLowerInvariant()), ap.Id);
        }

        public static ResultadoEdicion EditarAporte(Lote l, string id, float kg, MaterialEspecifico material, float humedadPct, string nota,
                                                    DateTime fechaUtc, string usuario, DateTime ahoraUtc)
        {
            var err = Comprobar(l, false) ?? ErrorAporte(kg, material, humedadPct, fechaUtc, ahoraUtc);
            if (err != null) return ResultadoEdicion.Error(err);
            var a = l.Aportes.Find(x => x != null && x.Id == id);
            if (a == null) return ResultadoEdicion.Error("La aportación ya no existe.");
            if (!string.IsNullOrEmpty(a.VolteoId)) return ResultadoEdicion.Error(MensajeVinculada);
            return EditarAporteInterno(l, a, kg, material, humedadPct, nota, fechaUtc, usuario, ahoraUtc);
        }

        public const string MensajeVinculada = "Este material se agregó al voltear: corrígelo o elimínalo desde «Registrar volteo».";

        static ResultadoEdicion EditarAporteInterno(Lote l, Aporte a, float kg, MaterialEspecifico material, float humedadPct, string nota,
                                                    DateTime fechaUtc, string usuario, DateTime ahoraUtc)
        {
            kg = Redondear(kg, 2);
            humedadPct = humedadPct > 0f ? Redondear(humedadPct, 1) : 0f;
            nota = ValidadorAporte.LimpiarNota(nota);
            var antes = Materiales.Resolver(a);
            var cambios = new List<string>();
            if (a.Kg != kg) cambios.Add($"peso {Num(a.Kg)} → {Num(kg)} kg");
            if (antes != material) cambios.Add($"material {Materiales.De(antes).Nombre} → {Materiales.De(material).Nombre}");
            if (a.HumedadPct != humedadPct) cambios.Add($"humedad {HumedadTexto(a.HumedadPct)} → {HumedadTexto(humedadPct)}");
            if (a.FechaUtc / TimeSpan.TicksPerMinute != fechaUtc.Ticks / TimeSpan.TicksPerMinute) cambios.Add($"fecha {Fecha(a.FechaUtc)} → {Fecha(fechaUtc.Ticks)}");
            if ((a.Nota ?? "") != nota) cambios.Add("nota");
            if (cambios.Count == 0) return ResultadoEdicion.Ok("No había cambios que guardar.", a.Id, true);

            a.Kg = kg; a.Especifico = material; a.Material = Materiales.De(material).Grupo; a.HumedadPct = humedadPct;
            a.FechaUtc = fechaUtc.Ticks; a.Nota = nota;
            a.EditadoPor = usuario; a.EditadoUtc = ahoraUtc.Ticks;
            Anotar(l, AccionCambio.Edicion, EntidadCambio.Aporte, a.Id,
                   (a.EsCargaInicial ? "Corrigió la carga inicial: " : "Cambió ") + string.Join(", ", cambios), usuario, ahoraUtc);
            return ResultadoEdicion.Ok(a.EsCargaInicial ? "Carga inicial actualizada." : "Aportación actualizada.", a.Id);
        }

        public static ResultadoEdicion EliminarAporte(Lote l, string id, string usuario, DateTime ahoraUtc)
        {
            var err = Comprobar(l, false);
            if (err != null) return ResultadoEdicion.Error(err);
            int i = l.Aportes.FindIndex(x => x != null && x.Id == id);
            if (i < 0) return ResultadoEdicion.Error("La aportación ya no existe.");
            var a = l.Aportes[i];
            if (!string.IsNullOrEmpty(a.VolteoId)) return ResultadoEdicion.Error(MensajeVinculada);
            if (a.EsCargaInicial)
                return ResultadoEdicion.Error("La carga inicial no se puede eliminar porque es la base del balance. Corrígela si el peso o el material están mal.");
            l.Aportes.RemoveAt(i);
            Anotar(l, AccionCambio.Eliminacion, EntidadCambio.Aporte, a.Id,
                   $"Eliminó la aportación de {Num(a.Kg)} kg de {Materiales.NombreDe(a).ToLowerInvariant()} del {Fecha(a.FechaUtc)} (registrada por {a.Usuario})",
                   usuario, ahoraUtc);
            return ResultadoEdicion.Ok("Aportación eliminada.", a.Id);
        }

        static string HumedadTexto(float h) => h > 0f ? Num(h) + " %" : "típica";

        // ---------------- Volteos (Control Manual) ----------------
        // Se permiten también en maduración (sin material nuevo). La duplicación se avisa, no se bloquea.
        // litros > 0: agua añadida al voltear (entra a la humedad estimada y a la pérdida de peso).
        // kgSeco > 0: material seco añadido al voltear; se registra como aportación vinculada (entra al balance C:N,
        // al peso de entrada, al rendimiento y a la fecha de madurez) y se corrige o elimina junto con el volteo.
        public const float LitrosMax = 1000f;
        public const string NotaAporteVolteo = "Agregado al voltear";

        public static readonly MaterialEspecifico[] MaterialesSecos =
            { MaterialEspecifico.Hojarasca, MaterialEspecifico.Paja, MaterialEspecifico.Aserrin, MaterialEspecifico.Carton, MaterialEspecifico.Papel };

        public static bool EsMaterialSeco(MaterialEspecifico m) => Array.IndexOf(MaterialesSecos, m) >= 0;

        public static ResultadoEdicion AgregarVolteo(Lote l, DateTime fechaUtc, bool conRiego, bool conMaterialSeco, string nota,
                                                     string usuario, DateTime ahoraUtc)
            => AgregarVolteo(l, fechaUtc, conRiego, 0f, conMaterialSeco, 0f, MaterialEspecifico.Hojarasca, nota, usuario, ahoraUtc);

        public static ResultadoEdicion AgregarVolteo(Lote l, DateTime fechaUtc, bool conRiego, float litros, bool conMaterialSeco,
                                                     float kgSeco, MaterialEspecifico materialSeco, string nota, string usuario, DateTime ahoraUtc)
        {
            var err = ComprobarVolteo(l) ?? ErrorFechaVolteo(l, fechaUtc, ahoraUtc) ?? ErrorCantidades(l, conRiego, litros, conMaterialSeco, kgSeco, materialSeco);
            if (err != null) return ResultadoEdicion.Error(err);
            string aviso = AvisoVolteoCercano(l, fechaUtc, null);
            var v = new VolteoCampo
            {
                Id = Guid.NewGuid().ToString("N"), FechaUtc = fechaUtc.Ticks, RegistradoUtc = ahoraUtc.Ticks,
                ConRiego = conRiego, LitrosAgua = conRiego ? Redondear(litros, 1) : 0f,
                ConMaterialSeco = conMaterialSeco, Nota = ValidadorAporte.LimpiarNota(nota), Usuario = usuario
            };
            if (conMaterialSeco && kgSeco > 0f)
            {
                var r = AgregarAporte(l, kgSeco, materialSeco, 0f, NotaAporteVolteo, fechaUtc, 0, usuario, ahoraUtc);
                if (!r.Exito) return r;
                Vincular(l, v, r.IdEntidad);
            }
            l.Volteos.Add(v);
            Anotar(l, AccionCambio.Creacion, EntidadCambio.Volteo, v.Id, $"Volteo del {Fecha(v.FechaUtc)}{Extras(v, l)}", usuario, ahoraUtc);
            return ResultadoEdicion.Ok(aviso == null ? "Volteo registrado." : "Volteo registrado. " + aviso, v.Id);
        }

        public static ResultadoEdicion EditarVolteo(Lote l, string id, DateTime fechaUtc, bool conRiego, bool conMaterialSeco, string nota,
                                                    string usuario, DateTime ahoraUtc)
        {
            var v = l?.Volteos?.Find(x => x != null && x.Id == id);
            var ap = v != null ? AporteDe(l, v) : null;
            return EditarVolteo(l, id, fechaUtc, conRiego, conRiego ? v?.LitrosAgua ?? 0f : 0f, conMaterialSeco, conMaterialSeco ? ap?.Kg ?? 0f : 0f,
                                ap != null ? Materiales.Resolver(ap) : MaterialEspecifico.Hojarasca, nota, usuario, ahoraUtc);
        }

        public static ResultadoEdicion EditarVolteo(Lote l, string id, DateTime fechaUtc, bool conRiego, float litros, bool conMaterialSeco,
                                                    float kgSeco, MaterialEspecifico materialSeco, string nota, string usuario, DateTime ahoraUtc)
        {
            var err = ComprobarVolteo(l) ?? ErrorFechaVolteo(l, fechaUtc, ahoraUtc);
            if (err != null) return ResultadoEdicion.Error(err);
            var v = l.Volteos.Find(x => x != null && x.Id == id);
            if (v == null) return ResultadoEdicion.Error("El volteo ya no existe.");
            var ap = AporteDe(l, v);
            nota = ValidadorAporte.LimpiarNota(nota);
            litros = conRiego ? Redondear(litros, 1) : 0f;
            kgSeco = conMaterialSeco ? Redondear(kgSeco, 2) : 0f;
            float kgAntes = ap?.Kg ?? 0f;
            // En maduración no entra material nuevo, pero se puede conservar (o quitar) el que ya estaba
            bool sinMaterialNuevo = ap != null && kgSeco == kgAntes && Materiales.Resolver(ap) == materialSeco;
            err = ErrorCantidades(l, conRiego, litros, conMaterialSeco, sinMaterialNuevo ? 0f : kgSeco, materialSeco);
            if (err != null) return ResultadoEdicion.Error(err);

            var cambios = new List<string>();
            if (v.FechaUtc / TimeSpan.TicksPerMinute != fechaUtc.Ticks / TimeSpan.TicksPerMinute) cambios.Add($"fecha {Fecha(v.FechaUtc)} → {Fecha(fechaUtc.Ticks)}");
            if (v.ConRiego != conRiego) cambios.Add(conRiego ? "marcó riego" : "quitó riego");
            if (v.LitrosAgua != litros) cambios.Add($"agua {Num(v.LitrosAgua)} → {Num(litros)} L");
            if (v.ConMaterialSeco != conMaterialSeco) cambios.Add(conMaterialSeco ? "marcó material seco" : "quitó material seco");
            if (kgAntes != kgSeco) cambios.Add($"material seco {Num(kgAntes)} → {Num(kgSeco)} kg");
            if (ap != null && kgSeco > 0f && Materiales.Resolver(ap) != materialSeco)
                cambios.Add($"material {Materiales.NombreDe(ap)} → {Materiales.De(materialSeco).Nombre}");
            if ((v.Nota ?? "") != nota) cambios.Add("nota");
            if (cambios.Count == 0) return ResultadoEdicion.Ok("No había cambios que guardar.", v.Id, true);

            // Aportación vinculada: se crea, corrige o elimina según lo nuevo
            if (kgSeco > 0f && ap == null)
            {
                var r = AgregarAporte(l, kgSeco, materialSeco, 0f, NotaAporteVolteo, fechaUtc, 0, usuario, ahoraUtc);
                if (!r.Exito) return r;
                Vincular(l, v, r.IdEntidad);
            }
            else if (kgSeco > 0f)
            {
                var r = EditarAporteInterno(l, ap, kgSeco, materialSeco, 0f, ap.Nota, fechaUtc, usuario, ahoraUtc);
                if (!r.Exito) return r;
            }
            else if (ap != null) QuitarAporteVinculado(l, v, ap, usuario, ahoraUtc);

            v.FechaUtc = fechaUtc.Ticks; v.ConRiego = conRiego; v.LitrosAgua = litros; v.ConMaterialSeco = conMaterialSeco; v.Nota = nota;
            v.EditadoPor = usuario; v.EditadoUtc = ahoraUtc.Ticks;
            Anotar(l, AccionCambio.Edicion, EntidadCambio.Volteo, v.Id, "Cambió " + string.Join(", ", cambios), usuario, ahoraUtc);
            return ResultadoEdicion.Ok("Volteo actualizado.", v.Id);
        }

        public static ResultadoEdicion EliminarVolteo(Lote l, string id, string usuario, DateTime ahoraUtc)
        {
            var err = ComprobarVolteo(l);
            if (err != null) return ResultadoEdicion.Error(err);
            int i = l.Volteos.FindIndex(x => x != null && x.Id == id);
            if (i < 0) return ResultadoEdicion.Error("El volteo ya no existe.");
            var v = l.Volteos[i];
            string extras = Extras(v, l);
            var ap = AporteDe(l, v);
            if (ap != null) QuitarAporteVinculado(l, v, ap, usuario, ahoraUtc);
            l.Volteos.RemoveAt(i);
            Anotar(l, AccionCambio.Eliminacion, EntidadCambio.Volteo, v.Id, $"Eliminó el volteo del {Fecha(v.FechaUtc)}{extras} (registrado por {v.Usuario})",
                   usuario, ahoraUtc);
            return ResultadoEdicion.Ok(ap != null ? "Volteo eliminado junto con el material seco que se agregó." : "Volteo eliminado.", v.Id);
        }

        // Aportación de material seco registrada con un volteo (null si no hay)
        public static Aporte AporteDe(Lote l, VolteoCampo v)
            => string.IsNullOrEmpty(v?.AporteId) || l?.Aportes == null ? null : l.Aportes.Find(a => a != null && a.Id == v.AporteId);

        static void Vincular(Lote l, VolteoCampo v, string idAporte)
        {
            v.AporteId = idAporte;
            l.Aportes.Find(a => a != null && a.Id == idAporte).VolteoId = v.Id;
        }

        static void QuitarAporteVinculado(Lote l, VolteoCampo v, Aporte ap, string usuario, DateTime ahoraUtc)
        {
            l.Aportes.Remove(ap);
            v.AporteId = null;
            Anotar(l, AccionCambio.Eliminacion, EntidadCambio.Aporte, ap.Id,
                   $"Quitó {Num(ap.Kg)} kg de {Materiales.NombreDe(ap).ToLowerInvariant()} agregados al voltear el {Fecha(v.FechaUtc)}", usuario, ahoraUtc);
        }

        static string ErrorCantidades(Lote l, bool conRiego, float litros, bool conSeco, float kgSeco, MaterialEspecifico material)
        {
            if (float.IsNaN(litros) || float.IsInfinity(litros) || litros < 0f) return "Los litros de agua deben ser un número positivo.";
            if (!conRiego && litros > 0f) return "Marca «También regué» para registrar litros de agua.";
            if (litros > LitrosMax) return $"El máximo por volteo es {LitrosMax.ToString("0", C)} L de agua.";
            if (float.IsNaN(kgSeco) || float.IsInfinity(kgSeco) || kgSeco < 0f) return "Los kilos de material seco deben ser un número positivo.";
            if (!conSeco && kgSeco > 0f) return "Marca «También agregué material seco» para registrar kilos.";
            if (kgSeco > 0f && kgSeco < ValidadorAporte.KgMin) return $"El mínimo de material seco es {ValidadorAporte.KgMin.ToString(C)} kg.";
            if (kgSeco > ValidadorAporte.KgMax) return $"El máximo de material seco es {ValidadorAporte.KgMax.ToString("0", C)} kg.";
            if (kgSeco > 0f && !EsMaterialSeco(material)) return "Elige un material seco: hojarasca, paja, aserrín, cartón o papel.";
            if (kgSeco > 0f && l.BloqueadoMaduracion)
                return "El lote está en maduración y ya no admite material nuevo. Registra el volteo sin kilos o quita el bloqueo en «Lote».";
            return null;
        }

        static string ComprobarVolteo(Lote l)
        {
            var err = Comprobar(l, true);
            if (err != null) return err.Replace("Las mediciones de campo son", "Los volteos son");
            if (l.Volteos == null) l.Volteos = new List<VolteoCampo>();
            return null;
        }

        // Un volteo no puede ser futuro ni anterior al inicio del lote
        static string ErrorFechaVolteo(Lote l, DateTime fechaUtc, DateTime ahoraUtc)
        {
            if (!ValidadorFechaMedicion.ValidarUtc(fechaUtc, ahoraUtc, out var ef)) return ef;
            if (l.CreadoUtc > 0 && fechaUtc.Ticks < l.CreadoUtc - TimeSpan.TicksPerMinute)
                return $"La fecha del volteo ({Fecha(fechaUtc.Ticks)}) es anterior al inicio del lote ({Fecha(l.CreadoUtc)}).";
            return null;
        }

        public const double HorasVolteoDuplicado = 12;

        // Aviso (no bloquea) si ya hay otro volteo a menos de 12 h: suele ser un registro repetido
        public static string AvisoVolteoCercano(Lote l, DateTime fechaUtc, string idExcluir)
        {
            if (l?.Volteos == null) return null;
            foreach (var v in l.Volteos)
            {
                if (v == null || v.Id == idExcluir) continue;
                double horas = Math.Abs(new TimeSpan(fechaUtc.Ticks - v.FechaUtc).TotalHours);
                if (horas < HorasVolteoDuplicado)
                    return $"Ojo: ya había un volteo registrado el {Fecha(v.FechaUtc)} (a {horas.ToString("0.#", C)} h). Si es el mismo, elimina uno de los dos.";
            }
            return null;
        }

        static string Extras(VolteoCampo v, Lote l) => DescribirExtras(v, AporteDe(l, v));

        // " con 3 L de agua y 5 kg de hojarasca seca" / " con riego" / ""
        public static string DescribirExtras(VolteoCampo v, Aporte ap)
        {
            var partes = new List<string>();
            if (v.ConRiego) partes.Add(v.LitrosAgua > 0f ? Num(v.LitrosAgua) + " L de agua" : "riego");
            if (v.ConMaterialSeco) partes.Add(ap != null ? $"{Num(ap.Kg)} kg de {Materiales.NombreDe(ap).ToLowerInvariant()}" : "material seco");
            return partes.Count == 0 ? "" : " con " + string.Join(" y ", partes);
        }

        // Volteos ordenados por fecha (los nulos se omiten)
        public static List<VolteoCampo> VolteosOrdenados(Lote l)
        {
            var lista = new List<VolteoCampo>();
            if (l?.Volteos != null) foreach (var v in l.Volteos) if (v != null) lista.Add(v);
            lista.Sort((a, b) => a.FechaUtc.CompareTo(b.FechaUtc));
            return lista;
        }

        // ---------------- Maduración y cosecha (Control Manual) ----------------
        public static ResultadoEdicion BloquearMaduracion(Lote l, bool bloquear, string usuario, DateTime ahoraUtc)
        {
            var err = Comprobar(l, true);
            if (err != null) return ResultadoEdicion.Error(err.Replace("Las mediciones de campo son", "La maduración y la cosecha son"));
            if (l.BloqueadoMaduracion == bloquear)
                return ResultadoEdicion.Ok(bloquear ? "El lote ya estaba en maduración." : "El lote no estaba bloqueado.", l.Id, true);
            l.BloqueadoMaduracion = bloquear;
            l.BloqueoUtc = bloquear ? ahoraUtc.Ticks : 0;
            Anotar(l, AccionCambio.Edicion, EntidadCambio.Lote, l.Id,
                   bloquear ? "Inició la maduración: el lote ya no admite aportaciones" : "Quitó el bloqueo de maduración: el lote vuelve a admitir aportaciones",
                   usuario, ahoraUtc);
            return ResultadoEdicion.Ok(bloquear ? "Maduración iniciada: el lote ya no admite aportaciones." : "Bloqueo quitado: el lote vuelve a admitir aportaciones.", l.Id);
        }

        public const float RendimientoMaximoAceptado = 120f;    // más del 120 % de lo que entró no es físicamente posible

        public static ResultadoEdicion RegistrarCosecha(Lote l, float pesoKg, DateTime fechaUtc, bool olorTierra, bool sinRestos, bool texturaSuelta,
                                                        string nota, string usuario, DateTime ahoraUtc)
        {
            var err = Comprobar(l, true);
            if (err != null) return ResultadoEdicion.Error(err.Replace("Las mediciones de campo son", "La cosecha es"));
            if (float.IsNaN(pesoKg) || float.IsInfinity(pesoKg) || pesoKg < ValidadorAporte.KgMin)
                return ResultadoEdicion.Error($"El peso cosechado debe ser de al menos {Num(ValidadorAporte.KgMin)} kg.");
            if (!ValidadorFechaMedicion.ValidarUtc(fechaUtc, ahoraUtc, out string errFecha)) return ResultadoEdicion.Error(errFecha);
            if (fechaUtc.Ticks < l.CreadoUtc - TimeSpan.TicksPerDay)
                return ResultadoEdicion.Error("La fecha de cosecha no puede ser anterior a la creación del lote.");
            var balance = Campo.BalanceLote.Calcular(l, fechaUtc.Ticks);
            if (balance.PesoEntradaKg <= 0f) return ResultadoEdicion.Error("El lote no tiene peso de entrada registrado: agrega la carga inicial antes de cosechar.");
            float rend = pesoKg / balance.PesoEntradaKg * 100f;
            if (rend > RendimientoMaximoAceptado)
                return ResultadoEdicion.Error(string.Format(C, "{0:0.##} kg es más de lo que entró al lote ({1:0.##} kg). Revisa el peso cosechado o las aportaciones.",
                                                            pesoKg, balance.PesoEntradaKg));

            l.Cosecha = new CosechaLote
            {
                FechaUtc = fechaUtc.Ticks, PesoKg = Redondear(pesoKg, 2), OlorTierra = olorTierra, SinRestos = sinRestos, TexturaSuelta = texturaSuelta,
                Usuario = usuario, Nota = ValidadorAporte.LimpiarNota(nota)
            };
            l.Estado = EstadoLote.Cosechado;
            var ev = Campo.EvaluacionCosecha.Evaluar(l);
            Anotar(l, AccionCambio.Edicion, EntidadCambio.Lote, l.Id,
                   string.Format(C, "Registró la cosecha: {0:0.##} kg de {1:0.##} kg de entrada (rendimiento {2:F0} %, calidad {3})",
                                 l.Cosecha.PesoKg, ev.PesoEntradaKg, ev.RendimientoPct, ev.Calidad), usuario, ahoraUtc);
            return ResultadoEdicion.Ok(string.Format(C, "Cosecha registrada: rendimiento {0:F0} %, calidad {1}.", ev.RendimientoPct, ev.Calidad), l.Id);
        }

        // Corregir una cosecha registrada por error: el lote vuelve a estar activo (y en maduración)
        public static ResultadoEdicion AnularCosecha(Lote l, string usuario, DateTime ahoraUtc)
        {
            if (l == null) return ResultadoEdicion.Error("No hay un lote seleccionado.");
            if (!l.TieneCosecha) return ResultadoEdicion.Error("El lote no tiene una cosecha registrada.");
            if (l.Cambios == null) l.Cambios = new List<CambioLote>();
            float peso = l.Cosecha.PesoKg;
            l.Cosecha = new CosechaLote();
            l.Estado = EstadoLote.Activo;
            l.BloqueadoMaduracion = true;
            if (l.BloqueoUtc == 0) l.BloqueoUtc = ahoraUtc.Ticks;
            Anotar(l, AccionCambio.Eliminacion, EntidadCambio.Lote, l.Id, $"Anuló la cosecha de {Num(peso)} kg: el lote vuelve a maduración", usuario, ahoraUtc);
            return ResultadoEdicion.Ok("Cosecha anulada: el lote vuelve a estar activo, en maduración.", l.Id);
        }

        // ---------------- Datos del lote ----------------
        // En un lote de simulación solo se puede cambiar el nombre: sus parámetros definen la simulación ya calculada
        // (cambiarlos haría que al reanudarlo saliera otra historia distinta).
        public const int ComposteraMax = 30;

        public static string LimpiarCompostera(string texto) => ColapsarEspacios(ValidadorCredenciales.LimpiarTexto(texto, ComposteraMax * 2));

        public static string ErrorCompostera(string limpio, ModoLote modo)
        {
            if (limpio.Length > ComposteraMax) return $"El nombre de la compostera no puede superar {ComposteraMax} caracteres.";
            if (modo == ModoLote.Manual && limpio.Length == 0) return "Escribe qué compostera es (por ejemplo «Cubeta A»).";
            return null;
        }

        public static ResultadoEdicion EditarLote(Lote l, string nombre, string compostera, TipoComposta tipo, float relacionCN, float aislamiento,
                                                  string usuario, DateTime ahoraUtc)
        {
            if (l == null) return ResultadoEdicion.Error("No hay un lote abierto.");
            if (l.Estado != EstadoLote.Activo) return ResultadoEdicion.Error(MensajeNoActivo(l));
            string n = ColapsarEspacios(ValidadorCredenciales.LimpiarTexto(nombre, NombreMax * 2));
            if (n.Length == 0) return ResultadoEdicion.Error("Escribe un nombre para el lote.");
            if (n.Length > NombreMax) return ResultadoEdicion.Error($"El nombre no puede superar {NombreMax} caracteres.");
            string comp = LimpiarCompostera(compostera);
            string errComp = ErrorCompostera(comp, l.Modo);
            if (errComp != null) return ResultadoEdicion.Error(errComp);
            if (!Enum.IsDefined(typeof(TipoComposta), tipo)) return ResultadoEdicion.Error("Tipo de compostera no válido.");

            var cambios = new List<string>();
            if (l.Nombre != n) cambios.Add($"nombre «{l.Nombre}» → «{n}»");
            if ((l.Compostera ?? "") != comp) cambios.Add($"compostera «{l.Compostera}» → «{comp}»");
            bool parametros = l.Tipo != tipo || l.RelacionCN != relacionCN || l.Aislamiento != aislamiento;
            if (parametros)
            {
                if (l.Modo != ModoLote.Manual)
                    return ResultadoEdicion.Error("En un lote de simulación solo se puede cambiar el nombre: sus parámetros definen la simulación ya calculada.");
                if (!RangosParametros.De(ModoLote.Manual, Parametro.RelacionCN).Contiene(relacionCN) ||
                    !RangosParametros.De(ModoLote.Manual, Parametro.Aislamiento).Contiene(aislamiento))
                    return ResultadoEdicion.Error("Material o cobertura fuera de rango.");
                if (l.Tipo != tipo) cambios.Add($"tipo {PerfilComposta.Crear(l.Tipo).Nombre} → {PerfilComposta.Crear(tipo).Nombre}");
                if (l.RelacionCN != relacionCN) cambios.Add($"material (C/N {Num(l.RelacionCN)} → {Num(relacionCN)})");
                if (l.Aislamiento != aislamiento) cambios.Add($"cobertura (aislamiento {Num(l.Aislamiento)} → {Num(aislamiento)})");
            }
            if (cambios.Count == 0) return ResultadoEdicion.Ok("No había cambios que guardar.", l.Id, true);

            l.Nombre = n; l.Compostera = comp; l.Tipo = tipo; l.RelacionCN = relacionCN; l.Aislamiento = aislamiento;
            Anotar(l, AccionCambio.Edicion, EntidadCambio.Lote, l.Id, "Cambió " + string.Join(", ", cambios), usuario, ahoraUtc);
            return ResultadoEdicion.Ok("Datos del lote actualizados.", l.Id);
        }

        public static void AnotarEliminacionLote(Lote l, string usuario, DateTime ahoraUtc)
            => Anotar(l, AccionCambio.Eliminacion, EntidadCambio.Lote, l.Id, $"Eliminó el lote «{l.Nombre}»", usuario, ahoraUtc);

        // ---------------- Copia profunda (para deshacer si el guardado falla) ----------------
        public static Lote Clonar(Lote l)
        {
            if (l == null) return null;
            var c = new Lote
            {
                Version = l.Version, Id = l.Id, Nombre = l.Nombre, Estado = l.Estado, Modo = l.Modo, RitmoReal = l.RitmoReal,
                Numero = l.Numero, Compostera = l.Compostera, Demo = l.Demo, BloqueadoMaduracion = l.BloqueadoMaduracion, BloqueoUtc = l.BloqueoUtc,
                Cosecha = l.Cosecha == null ? new CosechaLote() : new CosechaLote
                {
                    FechaUtc = l.Cosecha.FechaUtc, PesoKg = l.Cosecha.PesoKg, OlorTierra = l.Cosecha.OlorTierra, SinRestos = l.Cosecha.SinRestos,
                    TexturaSuelta = l.Cosecha.TexturaSuelta, Usuario = l.Cosecha.Usuario, Nota = l.Cosecha.Nota
                },
                Tipo = l.Tipo, PesoKg = l.PesoKg, RelacionCN = l.RelacionCN, HumedadInicial = l.HumedadInicial,
                Aislamiento = l.Aislamiento, TempAmbiente = l.TempAmbiente, Semilla = l.Semilla,
                CreadoPor = l.CreadoPor, CreadoUtc = l.CreadoUtc, ActualizadoUtc = l.ActualizadoUtc, TicksSimulados = l.TicksSimulados,
                Comandos = new List<Comando>(), Aportes = new List<Aporte>(), Informes = new List<InformeCampo>(), Cambios = new List<CambioLote>(),
                Volteos = new List<VolteoCampo>()
            };
            if (l.Volteos != null) foreach (var x in l.Volteos) if (x != null)
                c.Volteos.Add(new VolteoCampo { Id = x.Id, FechaUtc = x.FechaUtc, RegistradoUtc = x.RegistradoUtc, ConRiego = x.ConRiego, LitrosAgua = x.LitrosAgua,
                                                ConMaterialSeco = x.ConMaterialSeco, AporteId = x.AporteId, Nota = x.Nota, Usuario = x.Usuario,
                                                EditadoPor = x.EditadoPor, EditadoUtc = x.EditadoUtc });
            if (l.Comandos != null) foreach (var x in l.Comandos) if (x != null)
                c.Comandos.Add(new Comando { Tick = x.Tick, Tipo = x.Tipo, Valor = x.Valor, Usuario = x.Usuario, FechaUtc = x.FechaUtc, Ref = x.Ref });
            if (l.Aportes != null) foreach (var x in l.Aportes) if (x != null)
                c.Aportes.Add(new Aporte { Id = x.Id, FechaUtc = x.FechaUtc, Tick = x.Tick, Kg = x.Kg, Material = x.Material, Nota = x.Nota,
                                           Especifico = x.Especifico, HumedadPct = x.HumedadPct, EsCargaInicial = x.EsCargaInicial, VolteoId = x.VolteoId,
                                           Usuario = x.Usuario, EditadoPor = x.EditadoPor, EditadoUtc = x.EditadoUtc });
            if (l.Informes != null) foreach (var x in l.Informes) if (x != null)
                c.Informes.Add(new InformeCampo { Id = x.Id, FechaUtc = x.FechaUtc, Tick = x.Tick, Temperatura = x.Temperatura, Humedad = x.Humedad,
                                                  PesoKg = x.PesoKg, Nota = x.Nota, Usuario = x.Usuario, RegistradoUtc = x.RegistradoUtc,
                                                  EditadoPor = x.EditadoPor, EditadoUtc = x.EditadoUtc });
            if (l.Cambios != null) foreach (var x in l.Cambios) if (x != null)
                c.Cambios.Add(new CambioLote { FechaUtc = x.FechaUtc, Usuario = x.Usuario, Accion = x.Accion, Entidad = x.Entidad,
                                               IdEntidad = x.IdEntidad, Detalle = x.Detalle });
            return c;
        }

        // ---------------- Internos ----------------
        static string Comprobar(Lote l, bool requiereManual)
        {
            if (l == null) return "No hay un lote abierto.";
            if (l.Estado != EstadoLote.Activo) return MensajeNoActivo(l);
            if (requiereManual && l.Modo != ModoLote.Manual) return "Las mediciones de campo son solo para lotes de Control Manual.";
            if (l.Informes == null) l.Informes = new List<InformeCampo>();
            if (l.Aportes == null) l.Aportes = new List<Aporte>();
            if (l.Cambios == null) l.Cambios = new List<CambioLote>();
            return null;
        }

        static string ErrorMedicion(float t, float h, float p, DateTime fechaUtc, DateTime ahoraUtc)
        {
            if (float.IsNaN(t) || t < ValidadorInforme.TempMin || t > ValidadorInforme.TempMax)
                return $"La temperatura debe estar entre {ValidadorInforme.TempMin:F0} y {ValidadorInforme.TempMax:F0} °C.";
            if (float.IsNaN(h) || h < 0f || h > 100f) return "La humedad debe estar entre 0 y 100 %.";
            var rp = RangosParametros.De(ModoLote.Manual, Parametro.Peso);
            if (!rp.Contiene(p)) return $"El peso debe estar entre {Num(rp.Min)} y {rp.Max:F0} kg.";
            return ValidadorFechaMedicion.ValidarUtc(fechaUtc, ahoraUtc, out var e) ? null : e;
        }

        static string MensajeNoActivo(Lote l)
            => l.Estado == EstadoLote.Cosechado ? "El lote ya se cosechó y no se puede modificar." : "El lote está cerrado y ya no se puede modificar.";

        static string ErrorAporte(float kg, MaterialEspecifico material, float humedadPct, DateTime fechaUtc, DateTime ahoraUtc)
        {
            if (float.IsNaN(kg) || float.IsInfinity(kg) || kg < ValidadorAporte.KgMin || kg > ValidadorAporte.KgMax)
                return $"El peso debe estar entre {Num(ValidadorAporte.KgMin)} y {ValidadorAporte.KgMax:F0} kg.";
            if (!Materiales.EsValido(material)) return "Elige el material.";
            if (float.IsNaN(humedadPct) || (humedadPct != 0f && (humedadPct < Materiales.HumedadMin || humedadPct > Materiales.HumedadMax)))
                return $"La humedad del material debe estar entre {Materiales.HumedadMin:F0} y {Materiales.HumedadMax:F0} %.";
            return ValidadorFechaMedicion.ValidarUtc(fechaUtc, ahoraUtc, out var e) ? null : e;
        }

        static void Anotar(Lote l, AccionCambio accion, EntidadCambio entidad, string id, string detalle, string usuario, DateTime ahoraUtc)
        {
            l.Cambios.Add(new CambioLote { FechaUtc = ahoraUtc.Ticks, Usuario = usuario, Accion = accion, Entidad = entidad, IdEntidad = id, Detalle = detalle });
            l.ActualizadoUtc = ahoraUtc.Ticks;
        }

        static string ColapsarEspacios(string s)
        {
            var sb = new StringBuilder(s.Length);
            bool espacio = false;
            foreach (char ch in s)
            {
                if (char.IsWhiteSpace(ch)) { espacio = true; continue; }
                if (espacio && sb.Length > 0) sb.Append(' ');
                espacio = false;
                sb.Append(ch);
            }
            return sb.ToString();
        }

        static float Redondear(float v, int decimales) => (float)Math.Round(v, decimales);
        static string Num(float v) => v.ToString("0.##", C);
        static string Fecha(long ticksUtc)
            => ticksUtc <= 0 || ticksUtc > DateTime.MaxValue.Ticks ? "—" : new DateTime(ticksUtc, DateTimeKind.Utc).ToString("dd/MM/yyyy HH:mm", C) + " UTC";
    }
}
