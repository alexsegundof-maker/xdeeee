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
            Assert.AreEqual("fecha_utc,con_riego,litros_agua,con_material_seco,material_seco_kg,material_seco,usuario,nota,registrado_utc,editado_por,editado_utc", csv[0]);
            StringAssert.Contains(",sí,,no,,,luis,\"con, coma\",", csv[1]);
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
            // ---------------- Cantidades: litros de agua y kg de material seco ----------------
        static string VoltearCon(Lote l, DateTime f, float litros = 0f, float kg = 0f, MaterialEspecifico m = MaterialEspecifico.Hojarasca)
        {
            var r = EditorLote.AgregarVolteo(l, f, litros > 0f, litros, kg > 0f, kg, m, "", "luis", f);
            Assert.IsTrue(r.Exito, r.Mensaje);
            return r.IdEntidad;
        }

        [Test]
        public void Formulas_LitrosYKgParaLlegarALaHumedad()
        {
            // 20 kg al 50 %: (20·50 + 100·L) / (20 + L) = 55  →  L = 20·5/45 = 2,22 → 2,3 L (hacia arriba)
            Assert.AreEqual(2.3f, AnalisisCampo.LitrosParaHumedad(20f, 50f, 55f), 1e-4f);
            Assert.AreEqual(56.52f, AnalisisCampo.HumedadTrasAgregar(20f, 50f, 3f), 0.01f);
            Assert.AreEqual(55f, AnalisisCampo.HumedadTrasAgregar(20f, 50f, 20f * 5f / 45f), 1e-3f);
            // 20 kg al 70 % con hojarasca (20 % de humedad): k = 20·(70 − 55)/(55 − 20) = 8,57 → 8,6 kg
            Assert.AreEqual(8.6f, AnalisisCampo.KgSecoParaHumedad(20f, 70f, 55f, MaterialEspecifico.Hojarasca), 1e-4f);
            Assert.AreEqual(0f, AnalisisCampo.LitrosParaHumedad(20f, 60f, 55f));
            Assert.AreEqual(0f, AnalisisCampo.KgSecoParaHumedad(20f, 40f, 55f, MaterialEspecifico.Hojarasca));
        }

        [Test]
        public void ConLitros_SeGuardanYSeAuditan()
        {
            var l = LoteManual();
            VoltearCon(l, Ahora.AddDays(-1), litros: 3.26f);
            var v = l.Volteos.Single();
            Assert.IsTrue(v.ConRiego);
            Assert.AreEqual(3.3f, v.LitrosAgua, 1e-4f);
            StringAssert.Contains("con 3.3 L de agua", l.Cambios.Last().Detalle);
        }

        [Test]
        public void CantidadesInvalidas_SeRechazan()
        {
            var l = LoteManual();
            var f = Ahora.AddDays(-1);
            Assert.IsFalse(EditorLote.AgregarVolteo(l, f, true, -1f, false, 0f, MaterialEspecifico.Hojarasca, "", "luis", Ahora).Exito);
            Assert.IsFalse(EditorLote.AgregarVolteo(l, f, true, float.NaN, false, 0f, MaterialEspecifico.Hojarasca, "", "luis", Ahora).Exito);
            Assert.IsFalse(EditorLote.AgregarVolteo(l, f, true, 5000f, false, 0f, MaterialEspecifico.Hojarasca, "", "luis", Ahora).Exito);
            Assert.IsFalse(EditorLote.AgregarVolteo(l, f, false, 2f, false, 0f, MaterialEspecifico.Hojarasca, "", "luis", Ahora).Exito, "litros sin marcar riego");
            Assert.IsFalse(EditorLote.AgregarVolteo(l, f, false, 0f, false, 3f, MaterialEspecifico.Hojarasca, "", "luis", Ahora).Exito, "kg sin marcar material");
            var verde = EditorLote.AgregarVolteo(l, f, false, 0f, true, 3f, MaterialEspecifico.RestosCocina, "", "luis", Ahora);
            Assert.IsFalse(verde.Exito);
            StringAssert.Contains("material seco", verde.Mensaje);
            Assert.AreEqual(0, l.Volteos.Count);
            Assert.AreEqual(1, l.Aportes.Count, "solo la carga inicial");
        }

        [Test]
        public void MaterialSeco_CreaAportacionVinculadaQueCambiaElBalance()
        {
            var l = LoteManual();
            var antes = BalanceLote.Calcular(l);
            string id = VoltearCon(l, Ahora.AddDays(-1), kg: 5f, m: MaterialEspecifico.Carton);
            var v = l.Volteos.Single();
            var ap = EditorLote.AporteDe(l, v);
            Assert.IsNotNull(ap);
            Assert.AreEqual(5f, ap.Kg);
            Assert.AreEqual(MaterialEspecifico.Carton, ap.Especifico);
            Assert.AreEqual(id, ap.VolteoId);
            Assert.AreEqual(EditorLote.NotaAporteVolteo, ap.Nota);
            Assert.AreEqual(1, l.NumeroAportaciones);
            var despues = BalanceLote.Calcular(l);
            Assert.Greater(despues.RelacionCN, antes.RelacionCN, "el cartón sube la C:N");
            Assert.AreEqual(antes.PesoEntradaKg + 5f, despues.PesoEntradaKg, 1e-3f);
            StringAssert.Contains("con 5 kg de cartón", l.Cambios.Last().Detalle);

            // Desde el panel de aportaciones no se puede tocar: se corrige desde el volteo
            var e1 = EditorLote.EditarAporte(l, ap.Id, 9f, MaterialEspecifico.Carton, 0f, "", new DateTime(ap.FechaUtc, DateTimeKind.Utc), "ana", Ahora);
            Assert.IsFalse(e1.Exito);
            Assert.AreEqual(EditorLote.MensajeVinculada, e1.Mensaje);
            Assert.IsFalse(EditorLote.EliminarAporte(l, ap.Id, "ana", Ahora).Exito);
        }

        [Test]
        public void EditarVolteo_CorrigeCreaOQuitaLaAportacion()
        {
            var l = LoteManual();
            var f = Ahora.AddDays(-1);
            string id = VoltearCon(l, f);
            Assert.IsTrue(EditorLote.EditarVolteo(l, id, f, false, 0f, true, 4f, MaterialEspecifico.Paja, "", "ana", Ahora).Exito);
            Assert.AreEqual(4f, EditorLote.AporteDe(l, l.Volteos[0]).Kg);

            var r = EditorLote.EditarVolteo(l, id, f, false, 0f, true, 6f, MaterialEspecifico.Aserrin, "", "ana", Ahora);
            Assert.IsTrue(r.Exito, r.Mensaje);
            var ap = EditorLote.AporteDe(l, l.Volteos[0]);
            Assert.AreEqual(6f, ap.Kg);
            Assert.AreEqual(MaterialEspecifico.Aserrin, ap.Especifico);
            StringAssert.Contains("material seco 4 → 6 kg", l.Cambios.Last().Detalle);
            Assert.AreEqual(2, l.Aportes.Count);

            Assert.IsTrue(EditorLote.EditarVolteo(l, id, f, false, 0f, false, 0f, MaterialEspecifico.Hojarasca, "", "ana", Ahora).Exito);
            Assert.IsNull(EditorLote.AporteDe(l, l.Volteos[0]));
            Assert.AreEqual(1, l.Aportes.Count);
            Assert.IsTrue(l.Cambios.Any(c => c.Entidad == EntidadCambio.Aporte && c.Accion == AccionCambio.Eliminacion && c.Detalle.Contains("agregados al voltear")));
        }

        [Test]
        public void EliminarVolteo_QuitaSuMaterialSeco()
        {
            var l = LoteManual();
            string id = VoltearCon(l, Ahora.AddDays(-1), litros: 2f, kg: 3f);
            var r = EditorLote.EliminarVolteo(l, id, "ana", Ahora);
            Assert.IsTrue(r.Exito);
            StringAssert.Contains("junto con el material seco", r.Mensaje);
            Assert.AreEqual(1, l.Aportes.Count);
            StringAssert.Contains("2 L de agua y 3 kg de hojarasca seca", l.Cambios.Last().Detalle);
        }

        [Test]
        public void EnMaduracion_VolteoSinKilosSiConKilosNo()
        {
            var l = LoteManual();
            Medir(l, 30f, 50f, 80f, Ahora.AddDays(-3));
            Assert.IsTrue(EditorLote.BloquearMaduracion(l, true, "ana", Ahora.AddDays(-2)).Exito);
            var conKg = EditorLote.AgregarVolteo(l, Ahora.AddDays(-1), false, 0f, true, 2f, MaterialEspecifico.Hojarasca, "", "luis", Ahora);
            Assert.IsFalse(conKg.Exito);
            StringAssert.Contains("maduración", conKg.Mensaje);
            Assert.IsTrue(EditorLote.AgregarVolteo(l, Ahora.AddDays(-1), true, 3f, true, 0f, MaterialEspecifico.Hojarasca, "", "luis", Ahora).Exito);
        }

        [Test]
        public void Litros_EstimaHumedadCorregida()
        {
            var l = LoteManual(20);
            Medir(l, 50f, 30f, 80f, Ahora.AddDays(-2));
            var regar = AnalisisCampo.Analizar(l, Ahora).Recomendaciones.Single(r => r.Titulo == "Regar");
            StringAssert.Contains(" L de agua al voltear", regar.Detalle);

            // 80 kg al 30 % + 40 L → (2400 + 4000) / 120 = 53,3 %
            VoltearCon(l, Ahora.AddDays(-1), litros: 40f);
            var e = AnalisisCampo.Analizar(l, Ahora);
            Assert.AreEqual(53.33f, e.HumedadTrasVolteo.Value, 0.05f);
            var rec = e.Recomendaciones.Single(r => r.Titulo == "Humedad corregida al voltear");
            Assert.AreEqual(NivelEstado.Ok, rec.Nivel);
            StringAssert.Contains("Con 40 L de agua la humedad estimada pasó de 30 % a ≈53 %", rec.Detalle);
            Assert.IsFalse(e.Recomendaciones.Any(r => r.Titulo == "Regar"));
        }

        [Test]
        public void PocosLitros_PideMasAgua_YDemasiados_AvisaExceso()
        {
            var poco = LoteManual(20);
            Medir(poco, 50f, 30f, 80f, Ahora.AddDays(-2));
            VoltearCon(poco, Ahora.AddDays(-1), litros: 5f);
            var r1 = AnalisisCampo.Analizar(poco, Ahora).Recomendaciones.Single(r => r.Titulo == "Todavía falta agua");
            StringAssert.Contains("L más al voltear", r1.Detalle);

            var mucho = LoteManual(20);
            Medir(mucho, 50f, 55f, 80f, Ahora.AddDays(-2));
            VoltearCon(mucho, Ahora.AddDays(-1), litros: 60f);
            var r2 = AnalisisCampo.Analizar(mucho, Ahora).Recomendaciones.Single(r => r.Titulo == "Quedó demasiado húmeda");
            StringAssert.Contains("kg de hojarasca seca", r2.Detalle);
        }

        [Test]
        public void KgSeco_BajaLaHumedadEstimada()
        {
            var l = LoteManual(20);
            Medir(l, 50f, 75f, 40f, Ahora.AddDays(-2));
            var secar = AnalisisCampo.Analizar(l, Ahora).Recomendaciones.Single(r => r.Titulo == "Voltear y agregar material seco");
            StringAssert.Contains("kg de hojarasca seca", secar.Detalle);
            // 40 kg al 75 % + 15 kg de hojarasca al 20 % → (3000 + 300) / 55 = 60 %
            VoltearCon(l, Ahora.AddDays(-1), kg: 15f);
            var e = AnalisisCampo.Analizar(l, Ahora);
            Assert.AreEqual(60f, e.HumedadTrasVolteo.Value, 0.05f);
            Assert.IsTrue(e.Recomendaciones.Any(r => r.Titulo == "Humedad corregida al voltear"));
            Assert.IsFalse(e.Recomendaciones.Any(r => r.Titulo.StartsWith("Las aportaciones")), "no se repite el aviso del balance");
        }

        [Test]
        public void AguaEntreMediciones_NoCuentaComoPerdidaDePeso()
        {
            var l = LoteManual(20);
            Medir(l, 50f, 40f, 80f, Ahora.AddDays(-8));
            VoltearCon(l, Ahora.AddDays(-5), litros: 10f);
            Medir(l, 50f, 50f, 86f, Ahora.AddDays(-1));
            var e = AnalisisCampo.Analizar(l, Ahora);
            // Referencia 80 + 10 = 90 kg → perdió 4 kg (4,4 %); sin el agua parecería que ganó peso
            Assert.AreEqual(4f / 90f * 100f, e.PerdidaPesoTotalPct.Value, 0.01f);
        }

        [Test]
        public void Pronostico_ParteDeLaHumedadEstimada()
        {
            var l = LoteManual(20);
            Medir(l, 50f, 30f, 80f, Ahora.AddDays(-2));
            VoltearCon(l, Ahora.AddDays(-1), litros: 40f);
            var p = MotorPronostico.DesdeMediciones(l);
            Assert.AreEqual(53.3f, p.Perfil.HumedadInicial, 0.1f);
            StringAssert.Contains("Suma 40 kg agregados después de medir", p.Supuestos);
            var d = GeneradorDiagnostico.Generar(p, l, Ahora, x => x.ToString());
            var h = d.Estado.Single(x => x.Nombre == "Humedad");
            Assert.AreEqual("53 % (estimada)", h.Valor);
            Assert.AreEqual(NivelEstado.Ok, h.Nivel);
            Assert.IsFalse(d.Acciones.Any(a => a.Texto.StartsWith("Riega hoy")));
        }

        [Test]
        public void Diagnostico_RiegaHoyConLitros()
        {
            var l = LoteManual(20);
            Medir(l, 50f, 30f, 80f, Ahora.AddDays(-1));
            var d = GeneradorDiagnostico.Generar(MotorPronostico.DesdeMediciones(l), l, Ahora, x => x.ToString());
            StringAssert.Contains("L de agua al voltear", d.Acciones.First(a => a.Texto.StartsWith("Riega hoy")).Texto);
        }

        [Test]
        public void Sanear_SueltaVinculosRotos()
        {
            var l = LoteManual();
            VoltearCon(l, Ahora.AddDays(-2), kg: 3f);
            var v = l.Volteos[0];
            var ap = EditorLote.AporteDe(l, v);
            l.Volteos.Clear();                         // el volteo desapareció (archivo dañado)
            ReproductorLote.Sanear(l);
            Assert.IsNull(ap.VolteoId, "la aportación vuelve a ser editable");
            Assert.IsTrue(EditorLote.EliminarAporte(l, ap.Id, "ana", Ahora).Exito);

            var l2 = LoteManual();
            VoltearCon(l2, Ahora.AddDays(-2), kg: 3f);
            l2.Aportes.RemoveAll(a => !a.EsCargaInicial);
            l2.Volteos[0].LitrosAgua = float.NaN;
            ReproductorLote.Sanear(l2);
            Assert.IsNull(l2.Volteos[0].AporteId);
            Assert.AreEqual(0f, l2.Volteos[0].LitrosAgua);
        }

        [Test]
        public void ClonarYGuardar_ConservanCantidadesYVinculo()
        {
            var l = LoteManual();
            VoltearCon(l, Ahora.AddDays(-2), litros: 2.5f, kg: 3f);
            var c = EditorLote.Clonar(l);
            Assert.AreEqual(2.5f, c.Volteos[0].LitrosAgua);
            Assert.IsNotNull(EditorLote.AporteDe(c, c.Volteos[0]));
            Assert.AreEqual(c.Volteos[0].Id, EditorLote.AporteDe(c, c.Volteos[0]).VolteoId);

            var repo = new RepositorioLotesJson(new AlmacenMemoria(), new SerializadorPruebas());
            repo.Guardar(l);
            var leido = repo.Cargar(l.Id);
            Assert.AreEqual(2.5f, leido.Volteos[0].LitrosAgua);
            Assert.AreEqual(3f, EditorLote.AporteDe(leido, leido.Volteos[0]).Kg);
        }

        [Test]
        public void Exportacion_IncluyeLitrosYMaterial()
        {
            var l = LoteManual(20);
            VoltearCon(l, Ahora.AddDays(-3), litros: 2.5f, kg: 4f, m: MaterialEspecifico.Paja);
            var csv = ExportadorCsv.Volteos(l).Split('\n');
            StringAssert.Contains(",sí,2.5,sí,4,Paja,luis,", csv[1]);

            var p = Partes(ExportadorExcel.Generar(l, null, TimeZoneInfo.Utc, Ahora, "1.1.2"));
            var h = p["xl/worksheets/sheet3.xml"];
            var t = Textos(h);
            CollectionAssert.Contains(t, "Agua (L)");
            CollectionAssert.Contains(t, "Material seco (kg)");
            CollectionAssert.Contains(t, "Paja");
            double Num(string r) => double.Parse(h.Descendants(M + "c").First(c => (string)c.Attribute("r") == r).Element(M + "v").Value,
                                                 System.Globalization.CultureInfo.InvariantCulture);
            Assert.AreEqual(2.5, Num("D2"), 1e-9);
            Assert.AreEqual(4.0, Num("F2"), 1e-9);
            // El material también aparece en la hoja Aportes, con su nota
            CollectionAssert.Contains(Textos(p["xl/worksheets/sheet4.xml"]), EditorLote.NotaAporteVolteo);
        }
    }
}
