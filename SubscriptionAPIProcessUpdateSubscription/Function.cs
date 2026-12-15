using Amazon.Lambda.Core;
using Amazon.Lambda.Model;
using Newtonsoft.Json;
using Org.BouncyCastle.Asn1.Ocsp;
using ScanPay.DataModel.Model;
using ScanPay.Payment.Model;
using ScanPay.Queue.Model;
using ScanPay.SubscriptionService;
using ScanPay.Utility.Model;
using ScanPay.Utility.Model.AWS;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// Assembly attribute to enable the Lambda function's JSON input to be converted into a .NET class.
[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.Json.JsonSerializer))]

namespace ScanPay.Lambda.ProcessUpdateSubscription
{
    public class Function : BaseLambdaClient
    {
        private const string OperationName = "ProcessUpdateSubscription::FunctionHandler";

        public async Task<LambdaResponse> FunctionHandler(UpdateSubscriptionPayload data, ILambdaContext context)
        {
            if (FormatValue.IsNull(data))
            {
                return LambdaResponseFactory.BadRequest<LambdaResponse>();
            }

            await ExecApiAsync(
                context: context,
                operation: OperationName,
                request: data,
                action: async () =>
                {
                    await SubscriptionManager.ProcessUpdateSubscriptionAsync(
                        data,
                        context);

                    return true;
                },
                accountID: data?.AccountID ?? "",
                serviceName: "SubscriptionAPI",
                dataFactory: () => new Dictionary<string, string>
                {
                    ["component"] = "ProcessUpdateSubscription",
                    ["account_id"] = data?.AccountID ?? "",
                    ["promo_code"] = data?.PromoCode ?? ""
                });

            return LambdaResponseFactory.Success<LambdaResponse>();
        }
    }
}
