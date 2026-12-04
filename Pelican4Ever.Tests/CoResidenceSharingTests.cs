using Pelican4Ever.Core.Pets;
using Pelican4Ever.Core.World;
using Xunit;

namespace Pelican4Ever.Tests
{
    /// <summary>ADR-0014 / Épica 29: muebles y mascotas compartidos entre propietario e inquilino.</summary>
    public class CoResidenceSharingTests
    {
        private const long Owner = 111;
        private const long Tenant = -222; // los UniqueMultiplayerID pueden ser negativos
        private const long Visitor = 333;

        [Theory]
        [InlineData(true, 0, null, true)]   // host, casa sin mejorar, sin marca: se ordena una vez
        [InlineData(true, 0, "1", false)]   // ya ordenada: no se toca lo que colocaron los residentes
        [InlineData(false, 0, null, false)] // un cliente nunca reordena muebles
        [InlineData(true, 1, null, false)]  // casa mejorada: no aplica
        public void StarterInterior_IsArrangedOnlyOncePerResidence_TASK2901(bool isHost, int upgradeLevel, string? marker, bool expected)
        {
            Assert.Equal(expected, ResidenceInteriorLogic.ShouldArrangeStarterInterior(isHost, upgradeLevel, marker));
        }

        [Fact]
        public void TenantBed_IsAddedOncePerTenant_AndNotRecreatedWhenMoved_TASK2901()
        {
            // Primera vez con este inquilino y una sola cama: se añade y se marca.
            Assert.Equal((true, true), ResidenceInteriorLogic.DecideTenantBed(true, Tenant, null, 1));
            // Ya marcada para este inquilino: aunque recojan la cama para moverla (0-1 camas), no se crea otra.
            Assert.Equal((false, false), ResidenceInteriorLogic.DecideTenantBed(true, Tenant, Tenant.ToString(), 1));
            // Partida anterior con dos camas y sin marca: solo se marca.
            Assert.Equal((false, true), ResidenceInteriorLogic.DecideTenantBed(true, Tenant, null, 2));
            // Inquilino nuevo: recibe su cama.
            Assert.Equal((true, true), ResidenceInteriorLogic.DecideTenantBed(true, Tenant, "999", 1));
            // Sin inquilino o en un cliente: nada.
            Assert.Equal((false, false), ResidenceInteriorLogic.DecideTenantBed(true, null, null, 1));
            Assert.Equal((false, false), ResidenceInteriorLogic.DecideTenantBed(false, Tenant, null, 1));
        }

        [Fact]
        public void TenantCanTriggerPetAdoption_VisitorCannot_TASK2902()
        {
            var record = new PetAdoptionRecord();
            Assert.True(PetAdoptionLogic.RecordPurchase(record, "Pelican4Ever_Farm_02", 10, 7, 10, "Cat", "1"));

            long tenantSlotOwner = PetAdoptionLogic.ResolveAdoptionSlotOwner(Tenant, Owner, Tenant);
            long ownerSlotOwner = PetAdoptionLogic.ResolveAdoptionSlotOwner(Owner, Owner, Tenant);
            long visitorSlotOwner = PetAdoptionLogic.ResolveAdoptionSlotOwner(Visitor, Owner, Tenant);

            Assert.True(PetAdoptionLogic.CanTriggerAdoptionEvent(record, Tenant, tenantSlotOwner, "Pelican4Ever_Farm_02", 900));
            Assert.True(PetAdoptionLogic.CanTriggerAdoptionEvent(record, Owner, ownerSlotOwner, "Pelican4Ever_Farm_02", 900));
            Assert.False(PetAdoptionLogic.CanTriggerAdoptionEvent(record, Visitor, visitorSlotOwner, "Pelican4Ever_Farm_02", 900));
        }

        [Fact]
        public void ResidencePets_AreNotRemovedByTheOtherResident_TASK2902()
        {
            string[] residence = { "Pelican4Ever_Farm_02", "Pelican4Ever_Annex_02_North" };

            // Mascota del otro residente (o de un ex-inquilino) con casa en la residencia: se queda.
            Assert.False(PetAdoptionLogic.IsForeignPetForResidence(false, false, "Pelican4Ever_Farm_02", residence));
            Assert.False(PetAdoptionLogic.IsForeignPetForResidence(false, false, "pelican4ever_annex_02_north", residence));
            // Mascota propia o la vista previa de la adopción: nunca se retira.
            Assert.False(PetAdoptionLogic.IsForeignPetForResidence(true, false, "Farm", residence));
            Assert.False(PetAdoptionLogic.IsForeignPetForResidence(false, true, null, residence));
            // Mascota que vive en otra residencia o sin casa: ajena.
            Assert.True(PetAdoptionLogic.IsForeignPetForResidence(false, false, "Pelican4Ever_Farm_05", residence));
            Assert.True(PetAdoptionLogic.IsForeignPetForResidence(false, false, "", residence));
        }
    }
}
