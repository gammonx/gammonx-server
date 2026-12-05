using GammonX.Models.Contracts;

using System.Runtime.Serialization;
using System.Text.Json.Serialization;

namespace GammonX.Server.Contracts
{
    [DataContract]
    public class EventTurnTimerPayload : EventPayloadBase
    {
        [DataMember(Name = "activePlayer")]
        public Guid ActivePlayer { get; set; }

        [DataMember(Name = "turnExpiration")]
        public DateTime TurnExpiration { get; set; }

        /// <summary>Gets or sets the distributed warning identity, shared by all attempts for the same deadline.</summary>
        [DataMember(Name = "eventId", EmitDefaultValue = false)]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Guid? EventId { get; set; }
    }
}
