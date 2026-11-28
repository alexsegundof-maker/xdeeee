using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using Composta.Core;
using Composta.Core.Campo;
using Composta.Core.Exportacion;
using Composta.Core.Lotes;
using Composta.Core.Persistencia;
using Composta.Core.Pronostico;
using NUnit.Framework;

namespace Composta.Tests
{
    // Registro de volteos (Control Manual): validación, auditoría, efecto en el análisis y exportación
    public class VolteosTests
    {
        static readonly DateTime Ahora = new DateTime(2026, 6, 15, 18, 0, 0, DateTimeKind.Utc);
        static readonly XNamespace M = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        static Lote LoteManual(int diasAtras = 20, TipoComposta tipo = TipoComposta.Cerrada)
        {
            var inicio = Ahora.AddDays(-diasAtras);
            var l = Lote.Crear(PerfilComposta.Crear(tipo, 90f, true), 0, "ana", inicio, ModoLote.Manual);
            l.Compostera = "Compostero B";
            Assert.IsTrue(EditorLote.AgregarAporte(l, 90f, MaterialEspecifico.MezclaGenerica, 0f, "", inicio, 0, "ana", inicio, true).Exito);
            return l;
        }

        static void Medir(Lote l, float t, float h, float p, DateTime f)
            => Assert.IsTrue(EditorLote.AgregarMedicion(l, t, h, p, "", f, "ana", f).Exito);

        static string Voltear(Lote l, DateTime f, bool riego = false, bool seco = false, string nota = "")
        {
            var r = EditorLote.AgregarVolteo(l, f, riego, seco, nota, "luis", f);
            Assert.IsTrue(r.Exito, r.Mensaje);
            return r.IdEntidad;
        }

        // ---------------- Edición y auditoría ----------------
        [Test]
        public void Agregar_GuardaDatosYAnotaAuditoria()
        {
            var l = LoteManual();
            var f = Ahora.AddDays(-3);
            var r = EditorLote.AgregarVolteo(l, f, true, false, "  Olía a amoníaco  ", "luis", Ahora);
            Assert.IsTrue(r.Exito, r.Mensaje);
            Assert.AreEqual("Volteo registrado.", r.Mensaje);
            var v = l.Volteos.Single();
            Assert.AreEqual(f.Ticks, v.FechaUtc);
            Assert.AreEqual(Ahora.Ticks, v.RegistradoUtc);
            Assert.IsTrue(v.ConRiego);
            Assert.IsFalse(v.ConMaterialSeco);
            Assert.AreEqual("Olía a amoníaco", v.Nota);
            Assert.AreEqual("luis", v.Usuario);
            var c = l.Cambios.Last();
            Assert.AreEqual(EntidadCambio.Volteo, c.Entidad);
            Assert.AreEqual(AccionCambio.Creacion, c.Accion);
            StringAssert.Contains("con riego", c.Detalle);
        }

        [Test]
        public void FechaFutura_OAnteriorAlInicio_SeRechaza()
        {
            var l = LoteManual(10);
            Assert.IsFalse(EditorLote.AgregarVolteo(l, Ahora.AddHours(2), false, false, "", "luis", Ahora).Exito);
            var antes = EditorLote.AgregarVolteo(l, Ahora.AddDays(-11), false, false, "", "luis", Ahora);
            Assert.IsFalse(antes.Exito);
            StringAssert.Contains("anterior al inicio del lote", antes.Mensaje);
            Assert.AreEqual(0, l.Volteos.Count);
        }

        [Test]
        public void SoloLotesManualesActivos()
        {
            var sim = Lote.Crear(PerfilComposta.Crear(TipoComposta.Cerrada, 90f, true), 1, "ana", Ahora.AddDays(-5), ModoLote.Simular);
            Assert.IsFalse(EditorLote.AgregarVolteo(sim, Ahora.AddDays(-1), false, false, "", "luis", Ahora).Exito);

            var l = LoteManual();
            l.Estado = EstadoLote.Cerrado;
            Assert.IsFalse(EditorLote.AgregarVolteo(l, Ahora.AddDays(-1), false, false, "", "luis", Ahora).Exito);
            Assert.AreEqual(0, l.Volteos.Count);
        }

        [Test]
        public void VolteoCercano_AvisaPeroNoBloquea()
        {
            var l = LoteManual();
            string id = Voltear(l, Ahora.AddHours(-30));
            Assert.IsNull(EditorLote.AvisoVolteoCercano(l, Ahora.AddHours(-12), null));
            var r = EditorLote.AgregarVolteo(l, Ahora.AddHours(-26), false, false, "", "luis", Ahora);
            Assert.IsTrue(r.Exito);
            StringAssert.Contains("ya había un volteo", r.Mensaje);
            Assert.AreEqual(2, l.Volteos.Count);
            // Al corregir un volteo no se compara consigo mismo
            Assert.IsNotNull(EditorLote.AvisoVolteoCercano(l, Ahora.AddHours(-29), r.IdEntidad));
            Assert.IsNull(EditorLote.AvisoVolteoCercano(l, Ahora.AddHours(-4), id));
        }

        [Test]
        public void Editar_RegistraCambiosYSinCambiosNoAnota()
        {
            var l = LoteManual();
            string id = Voltear(l, Ahora.AddDays(-2));
            int cambios = l.Cambios.Count;
            var igual = EditorLote.EditarVolteo(l, id, Ahora.AddDays(-2), false, false, "", "ana", Ahora);
            Assert.IsTrue(igual.Exito && igual.SinCambios);
            Assert.AreEqual(cambios, l.Cambios.Count);

            var r = EditorLote.EditarVolteo(l, id, Ahora.AddDays(-1), false, true, "con paja", "ana", Ahora);
            Assert.IsTrue(r.Exito, r.Mensaje);
            var v = l.Volteos.Single();
            Assert.AreEqual(Ahora.AddDays(-1).Ticks, v.FechaUtc);
            Assert.IsTrue(v.ConMaterialSeco);
            Assert.AreEqual("ana", v.EditadoPor);
            var c = l.Cambios.Last();
            Assert.AreEqual(AccionCambio.Edicion, c.Accion);
            StringAssert.Contains("marcó material seco", c.Detalle);
            StringAssert.Contains("nota", c.Detalle);
        }

        [Test]
        public void Eliminar_QuitaYAudita()
        {
            var l = LoteManual();
            string id = Voltear(l, Ahora.AddDays(-2));
            Assert.IsFalse(EditorLote.EliminarVolteo(l, "no-existe", "ana", Ahora).Exito);
            Assert.IsTrue(EditorLote.EliminarVolteo(l, id, "ana", Ahora).Exito);
            Assert.AreEqual(0, l.Volteos.Count);
            Assert.AreEqual(AccionCambio.Eliminacion, l.Cambios.Last().Accion);
            StringAssert.Contains("registrado por luis", l.Cambios.Last().Detalle);
        }

        [Test]
        public void Clonar_CopiaVolteosIndependientes()
        {
            var l = LoteManual();
            Voltear(l, Ahora.AddDays(-2), true);
            var c = EditorLote.Clonar(l);
            Assert.AreEqual(1, c.Volteos.Count);
            c.Volteos[0].ConRiego = false;
            Assert.IsTrue(l.Volteos[0].ConRiego);
        }

        [Test]
        public void Persistencia_SobreviveAGuardarYCargar()
        {
            var repo = new RepositorioLotesJson(new AlmacenMemoria(), new SerializadorPruebas());
            var l = LoteManual();
            Voltear(l, Ahora.AddDays(-2), true, true, "nota ñ");
            repo.Guardar(l);
            var v = repo.Cargar(l.Id).Volteos.Single();
            Assert.AreEqual(l.Volteos[0].FechaUtc, v.FechaUtc);
            Assert.IsTrue(v.ConRiego && v.ConMaterialSeco);
            Assert.AreEqual("nota ñ", v.Nota);
        }

        [Test]
        public void Sanear_DescartaVolteosInvalidos()
        {
            var l = LoteManual();
            l.Volteos = null;
            ReproductorLote.Sanear(l);
            Assert.IsNotNull(l.Volteos);
            l.Volteos.Add(null);
            l.Volteos.Add(new VolteoCampo { Id = "x", FechaUtc = 0 });
            ReproductorLote.Sanear(l);
            Assert.AreEqual(0, l.Volteos.Count);
        }

        // ---------------- Análisis ----------------
        [Test]
        public void SinVoltearEnFaseCaliente_RecomiendaVoltear()
        {
            var l = LoteManual(20);
            Medir(l, 48f, 55f, 88f, Ahora.AddDays(-15));
            Voltear(l, Ahora.AddDays(-10));
            Medir(l, 55f, 55f, 85f, Ahora.AddDays(-1));
            var e = AnalisisCampo.Analizar(l, Ahora);
            Assert.AreEqual(1, e.Volteos);
            Assert.AreEqual(10f, e.DiasSinVoltear.Value, 0.01f);
            var rec = e.Recomendaciones.Single(r => r.Titulo.StartsWith("Voltea:"));
            Assert.AreEqual("Voltea: llevas 10 días sin voltear", rec.Titulo);
            Assert.AreEqual(NivelEstado.Aviso, rec.Nivel);

            // El diagnóstico de Predicción lo convierte en acción
            var d = GeneradorDiagnostico.Generar(MotorPronostico.DesdeMediciones(l), l, Ahora, x => x.ToString());
            Assert.IsTrue(d.Acciones.Any(a => a.Texto.StartsWith("Voltea hoy: llevas 10 días sin voltear")) ||
                          d.Acciones.Count == DiagnosticoPronostico.MaxAcciones,
                          string.Join(" | ", d.Acciones.Select(a => a.Texto)));
        }

        [Test]
        public void VolteoReciente_NoRecomiendaVoltear()
        {
            var l = LoteManual(20);
            Medir(l, 48f, 55f, 88f, Ahora.AddDays(-15));
            Voltear(l, Ahora.AddDays(-3));
            Medir(l, 55f, 55f, 85f, Ahora.AddDays(-1));
            Assert.IsFalse(AnalisisCampo.Analizar(l, Ahora).Recomendaciones.Any(r => r.Titulo.StartsWith("Voltea:")));
        }

        [Test]
        public void MuchosDiasSinVoltear_EsCritico()
        {
            var l = LoteManual(20);
            Medir(l, 48f, 55f, 88f, Ahora.AddDays(-15));
            Medir(l, 55f, 55f, 85f, Ahora.AddDays(-1));
            var rec = AnalisisCampo.Analizar(l, Ahora).Recomendaciones.Single(r => r.Titulo.StartsWith("Voltea:"));
            Assert.AreEqual("Voltea: no hay volteos registrados en 20 días", rec.Titulo);
            Assert.AreEqual(NivelEstado.Critico, rec.Nivel);
        }

        [Test]
        public void EnMaduracion_NoPideVoltear()
        {
            var l = LoteManual(20);
            Medir(l, 48f, 55f, 88f, Ahora.AddDays(-15));
            Medir(l, 55f, 55f, 85f, Ahora.AddDays(-1));
            Assert.IsTrue(EditorLote.BloquearMaduracion(l, true, "ana", Ahora).Exito);
            Assert.IsFalse(AnalisisCampo.Analizar(l, Ahora).Recomendaciones.Any(r => r.Titulo.StartsWith("Voltea:")));
        }

        [Test]
        public void BajadaTrasVoltear_SigueEnFaseCaliente()
        {
            var l = LoteManual(20);
            Medir(l, 58f, 55f, 88f, Ahora.AddDays(-7));
            Voltear(l, Ahora.AddHours(-20));
            Medir(l, 40f, 55f, 85f, Ahora.AddHours(-2));
            var e = AnalisisCampo.Analizar(l, Ahora);
            Assert.AreEqual(Etapa.Termofilica, e.Fase);
            StringAssert.Contains("volteaste 18 h antes de medir", e.ExplicacionFase);

            // Sin el volteo, la misma bajada no se explica así
            var sin = LoteManual(20);
            Medir(sin, 58f, 55f, 88f, Ahora.AddDays(-7));
            Medir(sin, 40f, 55f, 85f, Ahora.AddHours(-2));
            StringAssert.DoesNotContain("volteaste", AnalisisCampo.Analizar(sin, Ahora).ExplicacionFase ?? "");
        }

        [Test]
        public void RiegoAlVoltear_DespuesDeMedir_BajaLaAlertaDeHumedad()
        {
            var l = LoteManual(20);
            Medir(l, 50f, 30f, 88f, Ahora.AddDays(-2));
            Assert.IsTrue(AnalisisCampo.Analizar(l, Ahora).Recomendaciones.Any(r => r.Titulo == "Regar" && r.Nivel != NivelEstado.Ok));

            Voltear(l, Ahora.AddDays(-1), riego: true);
            var despues = AnalisisCampo.Analizar(l, Ahora);
            Assert.IsFalse(despues.Recomendaciones.Any(r => r.Titulo == "Regar"));
            Assert.IsTrue(despues.Recomendaciones.Any(r => r.Titulo == "Ya regaste después de la última medición" && r.Nivel == NivelEstado.Ok));
        }

        [Test]
        public void VolteoAntesDeLaMedicion_NoCuentaComoRiegoPendiente()
        {
            var l = LoteManual(20);
            Voltear(l, Ahora.AddDays(-3), riego: true);
            Medir(l, 50f, 30f, 88f, Ahora.AddDays(-2));
            Assert.IsTrue(AnalisisCampo.Analizar(l, Ahora).Recomendaciones.Any(r => r.Titulo == "Regar"));
        }

        [Test]
        public void MaterialSecoAlVoltear_BajaLaAlertaDeExcesoDeAgua()
        {
            var l = LoteManual(20);
            Medir(l, 50f, 80f, 88f, Ahora.AddDays(-2));
            Voltear(l, Ahora.AddDays(-1), seco: true);
            var e = AnalisisCampo.Analizar(l, Ahora);
            Assert.IsFalse(e.Recomendaciones.Any(r => r.Titulo == "Voltear y agregar material seco"));
            Assert.IsTrue(e.Recomendaciones.Any(r => r.Titulo.StartsWith("Ya agregaste material seco")));
        }

        // ---------------- Exportación ----------------
        static Dictionary<string, XDocument> Partes(byte[] zip)
        {
            var d = new Dictionary<string, XDocument>();
            using (var a = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
                foreach (var e in a.Entries)
                    if (e.FullName.EndsWith(".xml", StringComparison.Ordinal))
                        using (var s = e.Open()) d[e.FullName] = XDocument.Load(s);
            return d;
        }

        static List<string> Textos(XDocument hoja) => hoja.Descendants(M + "t").Select(t => t.Value).ToList();

        [Test]
        public void Excel_HojaVolteosConDiasEntreVolteos()
        {
            var l = LoteManual(20);
            Voltear(l, Ahora.AddDays(-10), riego: true, nota: "primera");
            Voltear(l, Ahora.AddDays(-5), seco: true);
            var p = Partes(ExportadorExcel.Generar(l, null, TimeZoneInfo.Utc, Ahora, "1.1.2"));
            var hojas = p["xl/workbook.xml"].Descendants(M + "sheet").Select(s => (string)s.Attribute("name")).ToArray();
            CollectionAssert.AreEqual(new[] { "Resumen", "Mediciones", "Volteos", "Aportes", "Cambios" }, hojas);

            var h = p["xl/worksheets/sheet3.xml"];
            Assert.AreEqual(3, h.Descendants(M + "row").Count());
            var t = Textos(h);
            CollectionAssert.Contains(t, "Fecha del volteo");
            CollectionAssert.Contains(t, "Días desde el anterior");
            CollectionAssert.Contains(t, "primera");
            var b3 = h.Descendants(M + "c").First(c => (string)c.Attribute("r") == "B3");
            Assert.AreEqual(5.0, double.Parse(b3.Element(M + "v").Value, System.Globalization.CultureInfo.InvariantCulture), 1e-9);

            var resumen = Textos(p["xl/worksheets/sheet1.xml"]);
            CollectionAssert.Contains(resumen, "Volteos registrados");
            CollectionAssert.Contains(resumen, "Último volteo");
        }

        [Test]
        public void Excel_SinVolteos_TieneNota()
        {
            var p = Partes(ExportadorExcel.Generar(LoteManual(), null, TimeZoneInfo.Utc, Ahora, "1.1.2"));
            CollectionAssert.Contains(Textos(p["xl/worksheets/sheet3.xml"]), "Todavía no hay volteos registrados en este lote.");
        }

        [Test]
        public void Consolidado_IncluyeVolteosConLote()
        {
            var a = LoteManual(20); a.Numero = 1; Voltear(a, Ahora.AddDays(-4));
            var b = LoteManual(20); b.Numero = 2; b.Compostera = "Compostero C"; Voltear(b, Ahora.AddDays(-3)); Voltear(b, Ahora.AddDays(-1));
            var p = Partes(ExportadorExcel.GenerarConsolidado(new List<Lote> { a, b }, TimeZoneInfo.Utc, Ahora, "1.1.2"));
            var h = p["xl/worksheets/sheet3.xml"];
            Assert.AreEqual(4, h.Descendants(M + "row").Count());
            var t = Textos(h);
            Assert.AreEqual(1, t.Count(x => x == "#001"));
            Assert.AreEqual(2, t.Count(x => x == "#002"));
            CollectionAssert.Contains(t, "Compostero C");
        }

        [Test]
        public void Csv_VolteosYResumen()
        {
            var l = LoteManual();
            Voltear(l, Ahora.AddDays(-2), riego: true, nota: "con, coma");
            var csv = ExportadorCsv.Volteos(l).Split('\n');
            Assert.AreEqual("fecha_utc,con_riego,con_material_seco,usuario,nota,registrado_utc,editado_por,editado_utc", csv[0]);
            StringAssert.Contains(",sí,no,luis,\"con, coma\",", csv[1]);
            StringAssert.Contains("volteos_registrados,1", ExportadorCsv.Resumen(l));
        }

        [Test]
        public void Demo_VolteosCoherentes()
        {
            var lotes = DatosDemo.Generar(Ahora, 1);
            Assert.IsTrue(lotes.Any(l => l.Volteos.Count > 0));
            foreach (var l in lotes)
                foreach (var v in l.Volteos)
                {
                    Assert.LessOrEqual(v.FechaUtc, Ahora.Ticks);
                    if (l.TieneCosecha) Assert.Less(v.FechaUtc, l.Cosecha.FechaUtc);
                }
        }
    }
}
