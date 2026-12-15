using Amazon.Lambda.Core;
using Newtonsoft.Json;
using Org.BouncyCastle.Asn1.Ocsp;
using ScanPay.Queue.Model;
using ScanPay.SubscriptionService;
using ScanPay.Utility.Model;
using ScanPay.DataModel.Model;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// Assembly attribute to enable the Lambda function's JSON input to be converted into a .NET class.
[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.Json.JsonSerializer))]

namespace ScanPay.Lambda.ProcessSubscription
{
    public class Function : BaseLambdaClient
    {
        private const string OperationName = "ProcessSubscription::FunctionHandler";

        public async Task<string> FunctionHandler(SubscriptionPayload data, ILambdaContext context)
        {
            return await ExecApiAsync(
                context: context,
                correlationID: FormatValue.NewID(),
                request: null,
                operation: OperationName,
                action: async () =>
                {
                    Logger.Info($"Enter - ProcessSubscription: request={JsonConvert.SerializeObject(data)}", context);
                    return await SubscriptionManager.ProcessCreateSubscriptionAsync(data, context);
                },
                accountID: "",
                serviceName: "SubscriptionAPI",
                dataFactory: () => new Dictionary<string, string>
                {
                    ["component"] = "ProcessSubscription",
                    ["lambda_request_id"] = context?.AwsRequestId ?? "",
                    ["operation"] = OperationName,
                });
        }
    }
}
